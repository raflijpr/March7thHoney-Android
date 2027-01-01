using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using Android.Text;
using Android.Util;
using Android.Views;
using Android.Views.InputMethods;
using Android.Webkit;
using Android.Widget;

namespace March7thHoney.AndroidApp.Services;

/// <summary>
///     Foreground overlay browser service allowing users to open <c>https://srtools.punklorde.org</c>,
///     local web panels, and arbitrary websites in a draggable, resizable floating window over other apps.
///     Includes a file-chooser bridge (<see cref="FloatingFileChooserActivity" />) so web file imports and
///     FreeSR JSON import/export work reliably inside the overlay.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class FloatingBrowserService : Service
{
    public const string ActionStart = "dev.march7th.honey.android.floating.START";
    public const string ActionStop = "dev.march7th.honey.android.floating.STOP";
    public const string ActionLoadUrl = "dev.march7th.honey.android.floating.LOAD_URL";
    public const string ActionToggleExpand = "dev.march7th.honey.android.floating.TOGGLE";
    public const string ExtraUrl = "url";

    private const string ChannelId = "march7th_floating_browser_channel";
    private const int NotificationId = 4702;
    private const string ExportPromptPrefix = "__m7_save_export__:";
    private const long MaxDirectImportBytes = 10 * 1024 * 1024;
    private const long MaxJsInjectBytes = 8 * 1024 * 1024;
    private const int MaxExportBytes = 25 * 1024 * 1024;

    private static readonly Color BgColor = Color.ParseColor("#0F1219");
    private static readonly Color SurfaceColor = Color.ParseColor("#181C27");
    private static readonly Color SurfaceAltColor = Color.ParseColor("#202636");
    private static readonly Color BorderColor = Color.ParseColor("#2B3348");
    private static readonly Color AccentCyan = Color.ParseColor("#54C3F7");
    private static readonly Color AccentPink = Color.ParseColor("#EB6F92");
    private static readonly Color GreenColor = Color.ParseColor("#4FD18B");
    private static readonly Color AmberColor = Color.ParseColor("#F6C177");
    private static readonly Color TextPrimary = Color.ParseColor("#EEF2F8");
    private static readonly Color TextSecondary = Color.ParseColor("#97A3B8");

    private static readonly float[] OpacitySteps = [1.0f, 0.85f, 0.72f, 0.58f];
    private static readonly HttpClient LocalImportClient = new() { Timeout = TimeSpan.FromSeconds(25) };

    private static FloatingBrowserService? _activeInstance;

    public static bool IsRunning { get; private set; }
    public static bool IsExpanded { get; private set; }
    public static string CurrentUrl { get; private set; } = FloatingBrowserBookmarks.DefaultUrl;
    public static event Action<bool>? OnRunningChanged;

    private IWindowManager? _windowManager;
    private WindowManagerLayoutParams? _layoutParams;
    private Handler _mainHandler = null!;

    // Root & modes
    private FrameLayout _rootContainer = null!;
    private FrameLayout _bubbleView = null!;
    private View _bubbleImportDot = null!;
    private FrameLayout _windowFrame = null!;

    // Window header
    private TextView _titleText = null!;
    private TextView _hostText = null!;
    private Button _importButton = null!;

    // Navigation & bookmarks
    private Button _backButton = null!;
    private Button _forwardButton = null!;
    private Button _starButton = null!;
    private EditText _urlInput = null!;
    private LinearLayout _bookmarksRow = null!;
    private View _progressBar = null!;
    private Android.Webkit.WebView _webView = null!;

    // In-overlay import sheet & status bar
    private FrameLayout _importSheetOverlay = null!;
    private TextView _importSheetHostText = null!;
    private TextView _overlayToastText = null!;
    private TextView _importStatusText = null!;
    private TextView _sizeLabelText = null!;

    // State
    private bool _viewAdded;
    private bool _isExpanded = true;
    private bool _tempHidden;
    private bool _pageHasFileInput;
    private bool _hostSupportsImport;
    private int _expandedX;
    private int _expandedY;
    private int _expandedW;
    private int _expandedH;
    private int _bubbleX;
    private int _bubbleY;
    private int _opacityIndex;
    private int _sizePresetIndex;
    private float _currentOpacity = 1.0f;
    private string _currentPageUrl = FloatingBrowserBookmarks.DefaultUrl;
    private int _localPort = 21000;
    private Action? _hideToastRunnable;

    public static void SetTemporaryHiddenForPicker(bool hidden)
    {
        var instance = _activeInstance;
        if (instance == null) return;
        instance._mainHandler.Post(() => instance.ApplyTemporaryHidden(hidden));
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnCreate()
    {
        base.OnCreate();
        _activeInstance = this;
        _mainHandler = new Handler(Looper.MainLooper!);
        _windowManager = GetSystemService(WindowService)?.JavaCast<IWindowManager>();
        _localPort = ResolveLocalHttpPort();
        _currentOpacity = FloatingBrowserBookmarks.GetOverlayOpacity(this);
        _opacityIndex = FindClosestOpacityIndex(_currentOpacity);

        EnsureNotificationChannel();
        BuildOverlayViews();
        IsRunning = true;
        OnRunningChanged?.Invoke(true);
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var action = intent?.Action ?? ActionStart;
        switch (action)
        {
            case ActionStop:
                StopSelf();
                return StartCommandResult.NotSticky;

            case ActionToggleExpand:
                if (!SettingsCanDrawOverlays())
                {
                    StopSelf();
                    return StartCommandResult.NotSticky;
                }
                PromoteToForeground("Floating browser active");
                EnsureOverlayAttached();
                SetExpanded(!_isExpanded);
                return StartCommandResult.NotSticky;

            case ActionLoadUrl:
                if (!SettingsCanDrawOverlays())
                {
                    StopSelf();
                    return StartCommandResult.NotSticky;
                }
                PromoteToForeground("Floating browser active");
                EnsureOverlayAttached();
                SetExpanded(true);
                var target = intent?.GetStringExtra(ExtraUrl);
                if (!string.IsNullOrWhiteSpace(target))
                    NavigateTo(target);
                return StartCommandResult.NotSticky;

            default:
                if (!SettingsCanDrawOverlays())
                {
                    Toast.MakeText(this, "Grant 'Display over other apps' permission first.", ToastLength.Long)?.Show();
                    StopSelf();
                    return StartCommandResult.NotSticky;
                }
                var startUrl = intent?.GetStringExtra(ExtraUrl);
                var initialUrl = FloatingBrowserBookmarks.NormalizeUrl(startUrl)
                                 ?? FloatingBrowserBookmarks.GetLastUrl(this);
                PromoteToForeground($"Floating browser · {FloatingBrowserBookmarks.GetDisplayHost(initialUrl)}");
                EnsureOverlayAttached();
                SetExpanded(true);
                NavigateTo(initialUrl);
                return StartCommandResult.NotSticky;
        }
    }

    public override void OnDestroy()
    {
        _activeInstance = null;
        IsRunning = false;
        IsExpanded = false;
        OnRunningChanged?.Invoke(false);

        FloatingFileChooserBridge.CancelPending();

        if (_viewAdded && _windowManager != null)
        {
            try { _windowManager.RemoveView(_rootContainer); }
            catch { /* view already detached */ }
            _viewAdded = false;
        }

        try
        {
            _webView.StopLoading();
            _webView.ClearHistory();
            _webView.SetWebChromeClient(null);
            _webView.SetDownloadListener(null);
            _webView.RemoveAllViews();
            _webView.Destroy();
        }
        catch
        {
            // Ignore cleanup errors on shutdown.
        }

        StopForegroundCompat();
        base.OnDestroy();
    }

    private bool SettingsCanDrawOverlays() =>
        !OperatingSystem.IsAndroidVersionAtLeast(23) || Android.Provider.Settings.CanDrawOverlays(this);

    private int ResolveLocalHttpPort()
    {
        try
        {
            var workDir = AssetBootstrapper.GetWorkDirectory(this);
            var port = AssetBootstrapper.LoadOrCreateConfig(workDir).HttpServer.Port;
            return port > 0 ? port : 21000;
        }
        catch
        {
            return 21000;
        }
    }

    private int ResolveLocalUid()
    {
        try
        {
            var workDir = AssetBootstrapper.GetWorkDirectory(this);
            var uid = AssetBootstrapper.LoadOrCreateConfig(workDir).ServerOption.LocalhostDefaultUid;
            return uid > 0 ? uid : 10001;
        }
        catch
        {
            return 10001;
        }
    }

    private void BuildOverlayViews()
    {
        var (screenW, screenH) = GetScreenSize();
        var (savedW, savedH) = FloatingBrowserBookmarks.GetSavedWindowSize(this);
        _expandedW = savedW > Dp(240)
            ? Math.Clamp(savedW, Dp(250), screenW - Dp(12))
            : Math.Clamp((int)(screenW * 0.92f), Dp(280), Dp(560));
        _expandedH = savedH > Dp(260)
            ? Math.Clamp(savedH, Dp(260), screenH - Dp(64))
            : Math.Clamp((int)(screenH * 0.62f), Dp(340), Dp(720));
        _expandedX = Math.Max(Dp(6), (screenW - _expandedW) / 2);
        _expandedY = Math.Clamp((screenH - _expandedH) / 3, Dp(36), Math.Max(Dp(36), screenH - _expandedH - Dp(16)));
        _bubbleX = Math.Max(Dp(8), screenW - Dp(62));
        _bubbleY = Math.Clamp(screenH / 3, Dp(64), Math.Max(Dp(64), screenH - Dp(96)));

        _rootContainer = new FrameLayout(this);

        // Collapsed floating bubble
        _bubbleView = new FrameLayout(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(Dp(54), Dp(54)),
            Visibility = ViewStates.Gone
        };
        _bubbleView.Background = MakeRoundedDrawable(SurfaceColor, AccentCyan, 99, 2);

        var bubbleStack = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };
        bubbleStack.SetGravity(GravityFlags.Center);
        var bubbleMain = new TextView(this) { Text = "SR", TextSize = 12f, Gravity = GravityFlags.Center };
        bubbleMain.SetTextColor(AccentCyan);
        bubbleMain.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        var bubbleSub = new TextView(this) { Text = "Web", TextSize = 9f, Gravity = GravityFlags.Center };
        bubbleSub.SetTextColor(TextSecondary);
        bubbleStack.AddView(bubbleMain);
        bubbleStack.AddView(bubbleSub);
        _bubbleView.AddView(bubbleStack);

        _bubbleImportDot = new View(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(Dp(12), Dp(12), GravityFlags.Top | GravityFlags.End),
            Background = MakeRoundedDrawable(GreenColor, BgColor, 99, 2),
            Visibility = ViewStates.Gone
        };
        _bubbleView.AddView(_bubbleImportDot);
        _bubbleView.SetOnTouchListener(new BubbleDragListener(this));
        _rootContainer.AddView(_bubbleView);

        // Expanded browser window
        _windowFrame = new FrameLayout(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent),
            Background = MakeRoundedDrawable(BgColor, AccentCyan, 16, 1)
        };
        _windowFrame.ClipToOutline = true;
        _windowFrame.Alpha = _currentOpacity;

        var windowCol = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };

        // Header / drag bar
        var headerBar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        headerBar.SetBackgroundColor(SurfaceColor);
        headerBar.SetPadding(Dp(8), Dp(6), Dp(6), Dp(6));
        headerBar.SetGravity(GravityFlags.CenterVertical);
        headerBar.SetOnTouchListener(new WindowDragListener(this));

        var grip = new TextView(this) { Text = "⋮⋮", TextSize = 13f };
        grip.SetTextColor(TextSecondary);
        grip.SetPadding(Dp(2), 0, Dp(6), 0);
        headerBar.AddView(grip);

        var titleCol = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        };
        _titleText = new TextView(this) { Text = "SRTools", TextSize = 12f };
        _titleText.SetSingleLine(true);
        _titleText.Ellipsize = TextUtils.TruncateAt.End;
        _titleText.SetTextColor(TextPrimary);
        _titleText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);

        _hostText = new TextView(this) { Text = "srtools.punklorde.org", TextSize = 10f };
        _hostText.SetSingleLine(true);
        _hostText.Ellipsize = TextUtils.TruncateAt.End;
        _hostText.SetTextColor(TextSecondary);
        titleCol.AddView(_titleText);
        titleCol.AddView(_hostText);
        headerBar.AddView(titleCol);

        _importButton = MakeHeaderPill("↑ Import", GreenColor, Color.ParseColor("#142A22"));
        _importButton.Click += (_, _) => OpenImportSheet();
        var importLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(26));
        importLp.RightMargin = Dp(4);
        headerBar.AddView(_importButton, importLp);

        var opacityBtn = MakeHeaderIconButton("◐", TextPrimary, SurfaceAltColor, BorderColor);
        opacityBtn.Click += (_, _) => CycleOpacity();
        headerBar.AddView(opacityBtn, MakeIconLp());

        var sizeBtn = MakeHeaderIconButton("⤢", TextPrimary, SurfaceAltColor, BorderColor);
        sizeBtn.Click += (_, _) => CycleWindowSize();
        headerBar.AddView(sizeBtn, MakeIconLp());

        var minBtn = MakeHeaderIconButton("—", TextPrimary, SurfaceAltColor, BorderColor);
        minBtn.Click += (_, _) => SetExpanded(false);
        headerBar.AddView(minBtn, MakeIconLp());

        var closeBtn = MakeHeaderIconButton("✕", AccentPink, Color.ParseColor("#4A1E2B"), AccentPink);
        closeBtn.Click += (_, _) => StopSelf();
        var closeLp = new LinearLayout.LayoutParams(Dp(26), Dp(26));
        headerBar.AddView(closeBtn, closeLp);

        windowCol.AddView(headerBar);

        // URL & navigation bar
        var navBar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        navBar.SetBackgroundColor(SurfaceAltColor);
        navBar.SetPadding(Dp(6), Dp(5), Dp(6), Dp(5));
        navBar.SetGravity(GravityFlags.CenterVertical);

        _backButton = MakeHeaderIconButton("‹", TextPrimary, SurfaceColor, BorderColor);
        _backButton.Click += (_, _) => { if (_webView.CanGoBack()) _webView.GoBack(); };
        navBar.AddView(_backButton, MakeIconLp());

        _forwardButton = MakeHeaderIconButton("›", TextSecondary, SurfaceColor, BorderColor);
        _forwardButton.Click += (_, _) => { if (_webView.CanGoForward()) _webView.GoForward(); };
        navBar.AddView(_forwardButton, MakeIconLp());

        var reloadBtn = MakeHeaderIconButton("↻", TextPrimary, SurfaceColor, BorderColor);
        reloadBtn.Click += (_, _) => _webView.Reload();
        navBar.AddView(reloadBtn, MakeIconLp());

        _urlInput = new EditText(this)
        {
            Text = FloatingBrowserBookmarks.DefaultUrl,
            Hint = "https://srtools.punklorde.org or any URL",
            TextSize = 11.5f,
            InputType = InputTypes.ClassText | InputTypes.TextVariationUri,
            ImeOptions = ImeAction.Go
        };
        _urlInput.SetSingleLine(true);
        _urlInput.SetTextColor(TextPrimary);
        _urlInput.SetHintTextColor(TextSecondary);
        _urlInput.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        _urlInput.SetPadding(Dp(8), Dp(4), Dp(8), Dp(4));
        _urlInput.Background = MakeRoundedDrawable(BgColor, BorderColor, 6, 1);
        _urlInput.EditorAction += (_, e) =>
        {
            if (e.ActionId is ImeAction.Go or ImeAction.Done or ImeAction.Search)
                NavigateFromAddressBar();
        };
        var urlLp = new LinearLayout.LayoutParams(0, Dp(28), 1f);
        urlLp.RightMargin = Dp(4);
        navBar.AddView(_urlInput, urlLp);

        _starButton = MakeHeaderIconButton("☆", AmberColor, SurfaceColor, BorderColor);
        _starButton.Click += (_, _) => ToggleBookmarkForCurrentUrl();
        navBar.AddView(_starButton, MakeIconLp());

        var goBtn = new Button(this)
        {
            Text = "Go",
            TextSize = 10.5f,
            Background = MakeRoundedDrawable(AccentCyan, AccentCyan, 6, 1)
        };
        goBtn.SetAllCaps(false);
        goBtn.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        goBtn.SetTextColor(Color.ParseColor("#081018"));
        goBtn.SetPadding(Dp(8), 0, Dp(8), 0);
        goBtn.SetMinimumWidth(0);
        goBtn.SetMinimumHeight(0);
        goBtn.Click += (_, _) => NavigateFromAddressBar();
        navBar.AddView(goBtn, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(26)));

        windowCol.AddView(navBar);

        // Quick bookmarks strip
        var bmScroll = new HorizontalScrollView(this)
        {
            HorizontalScrollBarEnabled = false,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        bmScroll.SetBackgroundColor(SurfaceColor);
        bmScroll.SetPadding(Dp(6), Dp(4), Dp(6), Dp(4));

        _bookmarksRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        bmScroll.AddView(_bookmarksRow);
        windowCol.AddView(bmScroll);

        // Progress bar
        var progressTrack = new FrameLayout(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(2))
        };
        progressTrack.SetBackgroundColor(SurfaceColor);
        _progressBar = new View(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent),
            Visibility = ViewStates.Invisible
        };
        _progressBar.SetBackgroundColor(AccentCyan);
        progressTrack.AddView(_progressBar);
        windowCol.AddView(progressTrack);

        // WebView
        _webView = new Android.Webkit.WebView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f)
        };
        ConfigureWebView(_webView);
        windowCol.AddView(_webView);

        // Bottom status strip + resize corner
        var bottomBar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        bottomBar.SetBackgroundColor(SurfaceColor);
        bottomBar.SetPadding(Dp(8), Dp(4), Dp(4), Dp(3));
        bottomBar.SetGravity(GravityFlags.CenterVertical);

        _importStatusText = new TextView(this) { Text = "● Ready", TextSize = 10f };
        _importStatusText.SetSingleLine(true);
        _importStatusText.Ellipsize = TextUtils.TruncateAt.End;
        _importStatusText.SetTextColor(GreenColor);
        bottomBar.AddView(_importStatusText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        _sizeLabelText = new TextView(this) { Text = "", TextSize = 9.5f };
        _sizeLabelText.SetTextColor(TextSecondary);
        _sizeLabelText.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        _sizeLabelText.SetPadding(Dp(4), 0, Dp(6), 0);
        bottomBar.AddView(_sizeLabelText);

        var resizeHandle = new TextView(this) { Text = "◢", TextSize = 14f, Gravity = GravityFlags.Center };
        resizeHandle.SetTextColor(AccentCyan);
        resizeHandle.SetPadding(Dp(8), 0, Dp(6), 0);
        resizeHandle.SetOnTouchListener(new WindowResizeListener(this));
        bottomBar.AddView(resizeHandle);

        windowCol.AddView(bottomBar);
        _windowFrame.AddView(windowCol);

        // Inline toast banner inside window
        _overlayToastText = new TextView(this)
        {
            TextSize = 11f,
            Gravity = GravityFlags.Center,
            Visibility = ViewStates.Gone,
            Background = MakeRoundedDrawable(Color.ParseColor("#142A22"), GreenColor, 8, 1)
        };
        _overlayToastText.SetTextColor(GreenColor);
        _overlayToastText.SetPadding(Dp(10), Dp(6), Dp(10), Dp(6));
        var toastLp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom);
        toastLp.SetMargins(Dp(10), 0, Dp(10), Dp(30));
        _windowFrame.AddView(_overlayToastText, toastLp);

        // In-overlay File Import Action Sheet (avoids AlertDialog WindowManager tokens from a Service)
        _importSheetOverlay = BuildImportSheet();
        _windowFrame.AddView(_importSheetOverlay);

        _rootContainer.AddView(_windowFrame);
        RebuildBookmarkChips();
        UpdateSizeLabel();
    }

    private FrameLayout BuildImportSheet()
    {
        var backdrop = new FrameLayout(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent),
            Visibility = ViewStates.Gone,
            Clickable = true
        };
        backdrop.SetBackgroundColor(Color.ParseColor("#B3000000"));
        backdrop.Click += (_, _) => backdrop.Visibility = ViewStates.Gone;

        var card = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom),
            Background = MakeRoundedDrawable(SurfaceColor, AccentCyan, 14, 1),
            Clickable = true
        };
        var cardLp = (FrameLayout.LayoutParams)card.LayoutParameters!;
        cardLp.SetMargins(Dp(8), Dp(8), Dp(8), Dp(8));
        card.SetPadding(Dp(12), Dp(12), Dp(12), Dp(12));

        var header = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        header.SetGravity(GravityFlags.CenterVertical);
        _importSheetHostText = new TextView(this) { Text = "Import File", TextSize = 12.5f };
        _importSheetHostText.SetTextColor(AccentCyan);
        _importSheetHostText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        header.AddView(_importSheetHostText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        var dismissBtn = MakeHeaderIconButton("✕", TextSecondary, SurfaceAltColor, BorderColor);
        dismissBtn.Click += (_, _) => backdrop.Visibility = ViewStates.Gone;
        header.AddView(dismissBtn, new LinearLayout.LayoutParams(Dp(24), Dp(24)));
        card.AddView(header);

        var hint = new TextView(this)
        {
            Text = "Pick a file for the current website or import a FreeSR JSON directly into your local server.",
            TextSize = 10.5f
        };
        hint.SetTextColor(TextSecondary);
        hint.SetPadding(0, Dp(4), 0, Dp(8));
        card.AddView(hint);

        card.AddView(MakeSheetOption(
            "↑ Import File to Website",
            "Select .json, .txt, images, or any file and attach it to the page's <input type=\"file\">.",
            SurfaceAltColor,
            BorderColor,
            TextPrimary,
            () =>
            {
                backdrop.Visibility = ViewStates.Gone;
                LaunchDirectWebsiteFileImport();
            }));

        card.AddView(MakeSheetOption(
            "⇄ Direct Import FreeSR JSON → Local Server",
            $"POSTs selected JSON to http://127.0.0.1:{_localPort}/sr-tools (UID {ResolveLocalUid()}).",
            Color.ParseColor("#122434"),
            AccentCyan,
            AccentCyan,
            () =>
            {
                backdrop.Visibility = ViewStates.Gone;
                LaunchDirectServerJsonImport();
            }));

        card.AddView(MakeSheetOption(
            "☆ Save / Remove Bookmark",
            "Add or remove the current website from quick bookmark chips.",
            SurfaceAltColor,
            BorderColor,
            AmberColor,
            () =>
            {
                backdrop.Visibility = ViewStates.Gone;
                ToggleBookmarkForCurrentUrl();
            }));

        card.AddView(MakeSheetOption(
            "↗ Open in External Browser",
            "Launch the current page in your default Android browser.",
            SurfaceAltColor,
            BorderColor,
            TextPrimary,
            () =>
            {
                backdrop.Visibility = ViewStates.Gone;
                OpenInExternalBrowser();
            }));

        backdrop.AddView(card);
        return backdrop;
    }

    private LinearLayout MakeSheetOption(
        string title,
        string subtitle,
        Color bg,
        Color border,
        Color titleColor,
        Action onClick)
    {
        var item = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Background = MakeRoundedDrawable(bg, border, 10, 1),
            Clickable = true
        };
        item.SetPadding(Dp(10), Dp(8), Dp(10), Dp(8));
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        lp.BottomMargin = Dp(6);
        item.LayoutParameters = lp;

        var titleView = new TextView(this) { Text = title, TextSize = 11.5f };
        titleView.SetTextColor(titleColor);
        titleView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        var subView = new TextView(this) { Text = subtitle, TextSize = 10f };
        subView.SetTextColor(TextSecondary);
        item.AddView(titleView);
        item.AddView(subView);
        item.Click += (_, _) => onClick();
        return item;
    }

    private void ConfigureWebView(Android.Webkit.WebView webView)
    {
        var settings = webView.Settings;
        settings.JavaScriptEnabled = true;
        settings.DomStorageEnabled = true;
        settings.AllowFileAccess = false;
        settings.AllowContentAccess = true;
        settings.BuiltInZoomControls = true;
        settings.DisplayZoomControls = false;
        settings.LoadWithOverviewMode = true;
        settings.UseWideViewPort = true;
        settings.MixedContentMode = MixedContentHandling.AlwaysAllow;
        settings.SetSupportMultipleWindows(false);

        webView.SetBackgroundColor(BgColor);
        webView.SetWebViewClient(new FloatingWebViewClient(this));
        webView.SetWebChromeClient(new FloatingWebChromeClient(this));
        webView.SetDownloadListener(new FloatingDownloadListener(this));
    }

    private void EnsureOverlayAttached()
    {
        if (_windowManager == null || _viewAdded) return;

        var flags = WindowManagerFlags.NotTouchModal | WindowManagerFlags.LayoutInScreen;
        if (!_isExpanded) flags |= WindowManagerFlags.NotFocusable;

        _layoutParams = new WindowManagerLayoutParams(
            _isExpanded ? _expandedW : Dp(54),
            _isExpanded ? _expandedH : Dp(54),
            WindowManagerTypes.ApplicationOverlay,
            flags,
            Format.Translucent)
        {
            Gravity = GravityFlags.Top | GravityFlags.Start,
            X = _isExpanded ? _expandedX : _bubbleX,
            Y = _isExpanded ? _expandedY : _bubbleY
        };

        try
        {
            _windowManager.AddView(_rootContainer, _layoutParams);
            _viewAdded = true;
        }
        catch (Exception ex)
        {
            Toast.MakeText(this, $"Could not show overlay: {ex.Message}", ToastLength.Long)?.Show();
            StopSelf();
        }
    }

    private void SetExpanded(bool expanded)
    {
        _isExpanded = expanded;
        IsExpanded = expanded;

        _windowFrame.Visibility = expanded ? ViewStates.Visible : ViewStates.Gone;
        _bubbleView.Visibility = expanded ? ViewStates.Gone : ViewStates.Visible;
        _importSheetOverlay.Visibility = ViewStates.Gone;

        if (_layoutParams != null && _windowManager != null && _viewAdded)
        {
            if (expanded)
            {
                _layoutParams.Width = _expandedW;
                _layoutParams.Height = _expandedH;
                _layoutParams.X = _expandedX;
                _layoutParams.Y = _expandedY;
                _layoutParams.Flags = WindowManagerFlags.NotTouchModal | WindowManagerFlags.LayoutInScreen;
            }
            else
            {
                HideSoftKeyboard();
                _layoutParams.Width = Dp(54);
                _layoutParams.Height = Dp(54);
                _layoutParams.X = _bubbleX;
                _layoutParams.Y = _bubbleY;
                _layoutParams.Flags = WindowManagerFlags.NotFocusable | WindowManagerFlags.NotTouchModal | WindowManagerFlags.LayoutInScreen;
            }

            try { _windowManager.UpdateViewLayout(_rootContainer, _layoutParams); }
            catch { /* ignore detached view */ }
        }
    }

    private void ApplyTemporaryHidden(bool hidden)
    {
        if (_tempHidden == hidden) return;
        _tempHidden = hidden;
        _rootContainer.Visibility = hidden ? ViewStates.Gone : ViewStates.Visible;

        if (_layoutParams != null && _windowManager != null && _viewAdded)
        {
            _layoutParams.Flags = (hidden || !_isExpanded)
                ? WindowManagerFlags.NotFocusable | WindowManagerFlags.NotTouchModal | WindowManagerFlags.LayoutInScreen
                : WindowManagerFlags.NotTouchModal | WindowManagerFlags.LayoutInScreen;
            try { _windowManager.UpdateViewLayout(_rootContainer, _layoutParams); }
            catch { /* ignore detached view */ }
        }
    }

    private void NavigateFromAddressBar()
    {
        var raw = _urlInput.Text ?? string.Empty;
        var normalized = FloatingBrowserBookmarks.NormalizeUrl(raw);
        if (normalized == null)
        {
            ShowOverlayToast("Enter a valid http:// or https:// URL.", isError: true);
            return;
        }
        HideSoftKeyboard();
        NavigateTo(normalized);
    }

    private void NavigateTo(string url)
    {
        var normalized = FloatingBrowserBookmarks.NormalizeUrl(url);
        if (normalized == null)
        {
            ShowOverlayToast("Unsupported URL scheme.", isError: true);
            return;
        }

        _currentPageUrl = normalized;
        CurrentUrl = normalized;
        FloatingBrowserBookmarks.SetLastUrl(this, normalized);
        _urlInput.Text = normalized;
        _hostText.Text = FloatingBrowserBookmarks.GetDisplayHost(normalized);
        _importSheetHostText.Text = $"Import File — {FloatingBrowserBookmarks.GetDisplayHost(normalized)}";
        _hostSupportsImport = FloatingBrowserBookmarks.IsFileImportSupportedHost(normalized);
        _pageHasFileInput = false;
        UpdateImportIndicators();
        UpdateStarButton();
        RebuildBookmarkChips();
        _webView.LoadUrl(normalized);
        UpdateNotification($"Floating browser · {FloatingBrowserBookmarks.GetDisplayHost(normalized)}");
    }

    private void RebuildBookmarkChips()
    {
        _bookmarksRow.RemoveAllViews();
        var bookmarks = FloatingBrowserBookmarks.GetAllBookmarks(this, _localPort);
        foreach (var bm in bookmarks)
        {
            var isActive = string.Equals(_currentPageUrl, bm.Url, StringComparison.OrdinalIgnoreCase)
                           || string.Equals(FloatingBrowserBookmarks.GetDisplayHost(_currentPageUrl),
                               FloatingBrowserBookmarks.GetDisplayHost(bm.Url),
                               StringComparison.OrdinalIgnoreCase) && _currentPageUrl.StartsWith(bm.Url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

            var chip = new TextView(this)
            {
                Text = bm.SupportsFileImport ? $"{bm.Label}" : bm.Label,
                TextSize = 10f,
                Background = MakeRoundedDrawable(
                    isActive ? AccentCyan : SurfaceAltColor,
                    isActive ? AccentCyan : BorderColor,
                    99,
                    1)
            };
            chip.SetTextColor(isActive ? Color.ParseColor("#081018") : TextPrimary);
            chip.SetTypeface(Typeface.DefaultBold, isActive ? TypefaceStyle.Bold : TypefaceStyle.Normal);
            chip.SetPadding(Dp(9), Dp(4), Dp(9), Dp(4));
            var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
            lp.RightMargin = Dp(5);
            chip.Click += (_, _) => NavigateTo(bm.Url);

            if (!bm.IsPreset)
            {
                chip.LongClick += (_, _) =>
                {
                    FloatingBrowserBookmarks.RemoveCustomBookmark(this, bm.Url);
                    RebuildBookmarkChips();
                    UpdateStarButton();
                    ShowOverlayToast($"Removed bookmark: {bm.Label}");
                };
            }

            _bookmarksRow.AddView(chip, lp);
        }
    }

    private void ToggleBookmarkForCurrentUrl()
    {
        if (FloatingBrowserBookmarks.IsCustomBookmark(this, _currentPageUrl))
        {
            FloatingBrowserBookmarks.RemoveCustomBookmark(this, _currentPageUrl);
            ShowOverlayToast("Removed from bookmarks");
        }
        else
        {
            var label = FloatingBrowserBookmarks.GetDisplayHost(_currentPageUrl);
            if (FloatingBrowserBookmarks.SaveCustomBookmark(this, label, _currentPageUrl))
                ShowOverlayToast($"Saved bookmark: {label} (long-press to remove)");
            else
                ShowOverlayToast("Cannot bookmark this URL.", isError: true);
        }
        UpdateStarButton();
        RebuildBookmarkChips();
    }

    private void UpdateStarButton()
    {
        var saved = FloatingBrowserBookmarks.IsCustomBookmark(this, _currentPageUrl);
        _starButton.Text = saved ? "★" : "☆";
        _starButton.SetTextColor(saved ? AmberColor : TextSecondary);
    }

    private void UpdateImportIndicators()
    {
        var host = FloatingBrowserBookmarks.GetDisplayHost(_currentPageUrl);
        var active = _hostSupportsImport || _pageHasFileInput;
        if (active)
        {
            _importButton.Text = "↑ Import";
            _importButton.SetTextColor(GreenColor);
            _importButton.Background = MakeRoundedDrawable(Color.ParseColor("#142A22"), GreenColor, 6, 1);
            _importStatusText.Text = _pageHasFileInput
                ? $"● File import detected · {host}"
                : $"● File import ready · {host}";
            _importStatusText.SetTextColor(GreenColor);
            _bubbleImportDot.Visibility = ViewStates.Visible;
        }
        else
        {
            _importButton.Text = "Import";
            _importButton.SetTextColor(TextSecondary);
            _importButton.Background = MakeRoundedDrawable(SurfaceAltColor, BorderColor, 6, 1);
            _importStatusText.Text = $"○ Standard site · {host}";
            _importStatusText.SetTextColor(TextSecondary);
            _bubbleImportDot.Visibility = ViewStates.Gone;
        }
    }

    private void OpenImportSheet()
    {
        _importSheetHostText.Text = $"Import File — {FloatingBrowserBookmarks.GetDisplayHost(_currentPageUrl)}";
        _importSheetOverlay.Visibility = ViewStates.Visible;
    }

    private void LaunchDirectWebsiteFileImport()
    {
        FloatingFileChooserBridge.OpenForDirectAction(
            this,
            [".json", ".txt", "application/json", "image/*", "*/*"],
            allowMultiple: false,
            "Import file into website",
            uris =>
            {
                if (uris == null || uris.Length == 0) return;
                _ = InjectSelectedFileIntoWebViewAsync(uris[0]);
            });
    }

    private async Task InjectSelectedFileIntoWebViewAsync(Android.Net.Uri uri)
    {
        try
        {
            var fileName = ResolveDisplayName(uri) ?? "import.json";
            var mimeType = ContentResolver?.GetType(uri) ?? "application/octet-stream";
            if (fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                mimeType = "application/json";

            byte[] bytes;
            await using (var stream = ContentResolver?.OpenInputStream(uri)
                                      ?? throw new InvalidOperationException("Unable to open selected file."))
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await stream.ReadAsync(buffer)) > 0)
                {
                    if (ms.Length + read > MaxJsInjectBytes)
                        throw new InvalidOperationException("File is larger than 8 MB. Use the website's own upload button.");
                    ms.Write(buffer, 0, read);
                }
                bytes = ms.ToArray();
            }

            var base64 = Convert.ToBase64String(bytes);
            var safeName = JsonValue.Create(fileName)!.ToJsonString();
            var safeMime = JsonValue.Create(mimeType)!.ToJsonString();
            var js = $$"""
                (function() {
                  var inputs = Array.from(document.querySelectorAll('input[type="file"]'));
                  if (!inputs.length) return 'no-input';
                  var input = inputs.find(function(i) { return !i.disabled; }) || inputs[0];
                  var bin = atob('{{base64}}');
                  var buf = new Uint8Array(bin.length);
                  for (var i = 0; i < bin.length; i++) buf[i] = bin.charCodeAt(i);
                  var file = new File([buf], {{safeName}}, { type: {{safeMime}} });
                  var dt = new DataTransfer();
                  dt.items.add(file);
                  input.files = dt.files;
                  input.dispatchEvent(new Event('input', { bubbles: true }));
                  input.dispatchEvent(new Event('change', { bubbles: true }));
                  return 'ok';
                })();
                """;

            _mainHandler.Post(() =>
            {
                _webView.EvaluateJavascript(js, new JsStringCallback(result =>
                {
                    var cleaned = (result ?? string.Empty).Trim('"');
                    if (cleaned == "ok")
                        ShowOverlayToast($"Imported {fileName} into website!");
                    else if (cleaned == "no-input")
                        ShowOverlayToast("Tap the site's Import button first (no file input on this view).", isError: true);
                    else
                        ShowOverlayToast($"Import returned: {cleaned}", isError: true);
                }));
            });
        }
        catch (Exception ex)
        {
            _mainHandler.Post(() => ShowOverlayToast($"Import failed: {ex.Message}", isError: true));
        }
    }

    private void LaunchDirectServerJsonImport()
    {
        FloatingFileChooserBridge.OpenForDirectAction(
            this,
            [".json", "application/json"],
            allowMultiple: false,
            "Select FreeSR JSON for local server",
            uris =>
            {
                if (uris == null || uris.Length == 0) return;
                _ = PostFreeSrJsonToLocalServerAsync(uris[0]);
            });
    }

    private async Task PostFreeSrJsonToLocalServerAsync(Android.Net.Uri uri)
    {
        var fileName = ResolveDisplayName(uri) ?? "freesr-data.json";
        try
        {
            string jsonText;
            await using (var stream = ContentResolver?.OpenInputStream(uri)
                                      ?? throw new InvalidOperationException("Unable to open selected file."))
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await stream.ReadAsync(buffer)) > 0)
                {
                    if (ms.Length + read > MaxDirectImportBytes)
                        throw new InvalidOperationException("JSON file exceeds 10 MB limit.");
                    ms.Write(buffer, 0, read);
                }
                jsonText = Encoding.UTF8.GetString(ms.ToArray());
            }

            var parsedData = JsonNode.Parse(jsonText)
                             ?? throw new InvalidOperationException("Selected file is not valid JSON.");

            var payload = new JsonObject
            {
                ["username"] = ResolveLocalUid().ToString(),
                ["password"] = "localhost",
                ["data"] = parsedData
            };

            var endpoint = $"http://127.0.0.1:{_localPort}/sr-tools";
            using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await LocalImportClient.PostAsync(endpoint, content);
            var body = (await response.Content.ReadAsStringAsync()).Trim();

            _mainHandler.Post(() =>
            {
                if (response.IsSuccessStatusCode)
                    ShowOverlayToast($"Synced {fileName} to local server!");
                else
                    ShowOverlayToast($"Server rejected import: {body}", isError: true);
            });
        }
        catch (Exception ex)
        {
            _mainHandler.Post(() => ShowOverlayToast($"Server import failed: {ex.Message}", isError: true));
        }
    }

    private string? ResolveDisplayName(Android.Net.Uri uri)
    {
        try
        {
            using var cursor = ContentResolver?.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
            if (cursor != null && cursor.MoveToFirst())
            {
                var idx = cursor.GetColumnIndex(IOpenableColumns.DisplayName);
                if (idx >= 0) return cursor.GetString(idx);
            }
        }
        catch
        {
            // Fall back to URI last path segment.
        }
        return uri.LastPathSegment;
    }

    private void SaveExportedDataUrl(string fileName, string mimeType, string dataUrlOrBase64)
    {
        try
        {
            var sanitized = FloatingBrowserBookmarks.SanitizeFileName(fileName, "freesr-data.json");
            var commaIdx = dataUrlOrBase64.IndexOf(',');
            var base64Part = dataUrlOrBase64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && commaIdx >= 0
                ? dataUrlOrBase64[(commaIdx + 1)..]
                : dataUrlOrBase64;

            var bytes = Convert.FromBase64String(base64Part);
            if (bytes.Length == 0)
            {
                ShowOverlayToast("Exported file is empty.", isError: true);
                return;
            }
            if (bytes.Length > MaxExportBytes)
            {
                ShowOverlayToast("Exported file is too large (> 25 MB).", isError: true);
                return;
            }

            if (OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                var values = new ContentValues();
                values.Put(MediaStore.IMediaColumns.DisplayName, sanitized);
                values.Put(MediaStore.IMediaColumns.MimeType, string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType);
                values.Put(MediaStore.IMediaColumns.RelativePath, Android.OS.Environment.DirectoryDownloads);

                var uri = ContentResolver?.Insert(MediaStore.Downloads.ExternalContentUri, values)
                          ?? throw new InvalidOperationException("MediaStore returned null URI.");
                using var output = ContentResolver?.OpenOutputStream(uri)
                                   ?? throw new InvalidOperationException("Could not open Downloads output stream.");
                output.Write(bytes, 0, bytes.Length);
                output.Flush();
            }
            else
            {
#pragma warning disable CS0618
                var downloads = Android.OS.Environment.GetExternalStoragePublicDirectory(
                    Android.OS.Environment.DirectoryDownloads)?.AbsolutePath;
#pragma warning restore CS0618
                var targetDir = !string.IsNullOrWhiteSpace(downloads)
                    ? downloads
                    : (GetExternalFilesDir(Android.OS.Environment.DirectoryDownloads)?.AbsolutePath ?? FilesDir!.AbsolutePath);
                Directory.CreateDirectory(targetDir);
                var dest = System.IO.Path.Combine(targetDir, sanitized);
                File.WriteAllBytes(dest, bytes);
            }

            ShowOverlayToast($"Saved {sanitized} to Downloads!");
        }
        catch (Exception ex)
        {
            ShowOverlayToast($"Save failed: {ex.Message}", isError: true);
        }
    }

    private void OpenInExternalBrowser()
    {
        try
        {
            var intent = new Intent(Intent.ActionView, Android.Net.Uri.Parse(_currentPageUrl));
            intent.AddFlags(ActivityFlags.NewTask);
            StartActivity(intent);
        }
        catch (Exception ex)
        {
            ShowOverlayToast($"Cannot open browser: {ex.Message}", isError: true);
        }
    }

    private void CycleOpacity()
    {
        _opacityIndex = (_opacityIndex + 1) % OpacitySteps.Length;
        _currentOpacity = OpacitySteps[_opacityIndex];
        _windowFrame.Alpha = _currentOpacity;
        FloatingBrowserBookmarks.SetOverlayOpacity(this, _currentOpacity);
        ShowOverlayToast($"Opacity: {(int)Math.Round(_currentOpacity * 100)}%");
    }

    private void CycleWindowSize()
    {
        var (screenW, screenH) = GetScreenSize();
        _sizePresetIndex = (_sizePresetIndex + 1) % 3;
        var (w, h, label) = _sizePresetIndex switch
        {
            1 => (screenW - Dp(16), (int)(screenH * 0.80f), "Large"),
            2 => (Math.Clamp((int)(screenW * 0.72f), Dp(260), Dp(360)), Math.Clamp((int)(screenH * 0.44f), Dp(280), Dp(420)), "Compact"),
            _ => (Math.Clamp((int)(screenW * 0.92f), Dp(280), Dp(560)), Math.Clamp((int)(screenH * 0.62f), Dp(340), Dp(720)), "Medium")
        };
        ApplyWindowSize(w, h);
        ShowOverlayToast($"Window size: {label}");
    }

    private void ApplyWindowSize(int widthPx, int heightPx)
    {
        var (screenW, screenH) = GetScreenSize();
        _expandedW = Math.Clamp(widthPx, Dp(250), screenW - Dp(10));
        _expandedH = Math.Clamp(heightPx, Dp(260), screenH - Dp(56));
        _expandedX = Math.Clamp(_expandedX, Dp(4), Math.Max(Dp(4), screenW - _expandedW - Dp(4)));
        _expandedY = Math.Clamp(_expandedY, Dp(24), Math.Max(Dp(24), screenH - _expandedH - Dp(8)));

        if (_layoutParams != null && _windowManager != null && _viewAdded && _isExpanded)
        {
            _layoutParams.Width = _expandedW;
            _layoutParams.Height = _expandedH;
            _layoutParams.X = _expandedX;
            _layoutParams.Y = _expandedY;
            try { _windowManager.UpdateViewLayout(_rootContainer, _layoutParams); }
            catch { /* ignore detached view */ }
        }
        UpdateSizeLabel();
        FloatingBrowserBookmarks.SetSavedWindowSize(this, _expandedW, _expandedH);
    }

    private void UpdateSizeLabel()
    {
        var density = Resources?.DisplayMetrics?.Density ?? 1f;
        var wDp = (int)Math.Round(_expandedW / Math.Max(1f, density));
        var hDp = (int)Math.Round(_expandedH / Math.Max(1f, density));
        _sizeLabelText.Text = $"{wDp}×{hDp}";
    }

    private void ShowOverlayToast(string message, bool isError = false)
    {
        _overlayToastText.Text = message;
        if (isError)
        {
            _overlayToastText.SetTextColor(AccentPink);
            _overlayToastText.Background = MakeRoundedDrawable(Color.ParseColor("#3B1823"), AccentPink, 8, 1);
        }
        else
        {
            _overlayToastText.SetTextColor(GreenColor);
            _overlayToastText.Background = MakeRoundedDrawable(Color.ParseColor("#142A22"), GreenColor, 8, 1);
        }
        _overlayToastText.Visibility = ViewStates.Visible;

        if (_hideToastRunnable != null)
            _mainHandler.RemoveCallbacks(_hideToastRunnable);
        _hideToastRunnable = () => _overlayToastText.Visibility = ViewStates.Gone;
        _mainHandler.PostDelayed(_hideToastRunnable, 2800);
    }

    private void HideSoftKeyboard()
    {
        try
        {
            var imm = GetSystemService(InputMethodService) as InputMethodManager;
            if (_urlInput.WindowToken != null)
                imm?.HideSoftInputFromWindow(_urlInput.WindowToken, HideSoftInputFlags.None);
        }
        catch
        {
            // Ignore keyboard hide issues inside overlays.
        }
    }

    private void InjectPageHelpers(Android.Webkit.WebView view)
    {
        // 1. Detect whether the current page contains any <input type="file"> element.
        view.EvaluateJavascript(
            "(function(){return document.querySelector('input[type=\"file\"]')?'1':'0';})();",
            new JsStringCallback(val =>
            {
                _pageHasFileInput = (val ?? string.Empty).Contains('1');
                UpdateImportIndicators();
            }));

        // 2. Intercept blob:/data: <a download> clicks (both DOM-attached and programmatic a.click())
        //    so SRTools JSON exports save to Android Downloads.
        const string hookJs = """
            (function() {
              if (window.__m7ExportHooked) return;
              window.__m7ExportHooked = true;
              function handleAnchor(a) {
                if (!a || !a.href) return false;
                var href = a.href;
                var name = a.getAttribute('download') || 'freesr-data.json';
                if (href.indexOf('data:') === 0) {
                  var mime = (href.match(/^data:([^;,]+)/) || [])[1] || 'application/octet-stream';
                  window.prompt('__m7_save_export__:' + JSON.stringify({ name: name, mime: mime, data: href }));
                  return true;
                }
                if (href.indexOf('blob:') === 0) {
                  fetch(href).then(function(r) { return r.blob(); }).then(function(blob) {
                    var reader = new FileReader();
                    reader.onloadend = function() {
                      window.prompt('__m7_save_export__:' + JSON.stringify({ name: name, mime: blob.type || 'application/octet-stream', data: reader.result }));
                    };
                    reader.readAsDataURL(blob);
                  }).catch(function() {});
                  return true;
                }
                return false;
              }
              document.addEventListener('click', function(ev) {
                var a = ev.target && ev.target.closest ? ev.target.closest('a[download]') : null;
                if (a && handleAnchor(a)) ev.preventDefault();
              }, true);
              var origClick = HTMLAnchorElement.prototype.click;
              HTMLAnchorElement.prototype.click = function() {
                if (this.hasAttribute && this.hasAttribute('download') && handleAnchor(this)) return;
                return origClick.apply(this, arguments);
              };
            })();
            """;
        view.EvaluateJavascript(hookJs, null);
    }

    private (int Width, int Height) GetScreenSize()
    {
        var metrics = Resources?.DisplayMetrics;
        var w = metrics?.WidthPixels ?? 1080;
        var h = metrics?.HeightPixels ?? 2200;
        return (Math.Max(w, 320), Math.Max(h, 480));
    }

    private static int FindClosestOpacityIndex(float opacity)
    {
        var bestIdx = 0;
        var bestDiff = float.MaxValue;
        for (var i = 0; i < OpacitySteps.Length; i++)
        {
            var diff = Math.Abs(OpacitySteps[i] - opacity);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private void PromoteToForeground(string text)
    {
        var notification = BuildNotification(text);
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            StartForeground(NotificationId, notification, ForegroundService.TypeDataSync);
        else
            StartForeground(NotificationId, notification);
    }

    private void UpdateNotification(string text)
    {
        var manager = GetSystemService(NotificationService) as NotificationManager;
        manager?.Notify(NotificationId, BuildNotification(text));
    }

    private void StopForegroundCompat()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(24))
            StopForeground(StopForegroundFlags.Remove);
        else
        {
#pragma warning disable CA1422
            StopForeground(true);
#pragma warning restore CA1422
        }
    }

    private Notification BuildNotification(string contentText)
    {
        var toggleIntent = new Intent(this, typeof(FloatingBrowserService));
        toggleIntent.SetAction(ActionToggleExpand);
        var togglePending = PendingIntent.GetService(
            this, 10, toggleIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        var stopIntent = new Intent(this, typeof(FloatingBrowserService));
        stopIntent.SetAction(ActionStop);
        var stopPending = PendingIntent.GetService(
            this, 11, stopIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        var builder = new Notification.Builder(this, ChannelId)
            .SetContentTitle("Floating Browser")
            .SetContentText(contentText)
            .SetSmallIcon(Resource.Drawable.ic_stat_server)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetContentIntent(togglePending)
            .AddAction(new Notification.Action.Builder(null, "Show / Hide", togglePending).Build())
            .AddAction(new Notification.Action.Builder(null, "Close", stopPending).Build());

        return builder.Build();
    }

    private void EnsureNotificationChannel()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        var manager = GetSystemService(NotificationService) as NotificationManager;
        if (manager == null || manager.GetNotificationChannel(ChannelId) != null) return;

        var channel = new NotificationChannel(ChannelId, "Floating Browser", NotificationImportance.Low)
        {
            Description = "Keeps the floating SRTools & web browser overlay active over other apps"
        };
        manager.CreateNotificationChannel(channel);
    }

    private Button MakeHeaderPill(string text, Color fg, Color bg)
    {
        var btn = new Button(this)
        {
            Text = text,
            TextSize = 10f,
            Background = MakeRoundedDrawable(bg, fg, 6, 1)
        };
        btn.SetAllCaps(false);
        btn.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        btn.SetTextColor(fg);
        btn.SetPadding(Dp(8), 0, Dp(8), 0);
        btn.SetMinimumWidth(0);
        btn.SetMinimumHeight(0);
        return btn;
    }

    private Button MakeHeaderIconButton(string text, Color fg, Color bg, Color border)
    {
        var btn = new Button(this)
        {
            Text = text,
            TextSize = 12f,
            Background = MakeRoundedDrawable(bg, border, 6, 1)
        };
        btn.SetAllCaps(false);
        btn.SetTextColor(fg);
        btn.SetPadding(0, 0, 0, 0);
        btn.SetMinimumWidth(0);
        btn.SetMinimumHeight(0);
        return btn;
    }

    private LinearLayout.LayoutParams MakeIconLp()
    {
        var lp = new LinearLayout.LayoutParams(Dp(26), Dp(26));
        lp.RightMargin = Dp(4);
        return lp;
    }

    private GradientDrawable MakeRoundedDrawable(Color fill, Color stroke, int radiusDp, int strokeDp)
    {
        var d = new GradientDrawable();
        d.SetColor(fill);
        d.SetCornerRadius(Dp(radiusDp));
        d.SetStroke(Dp(strokeDp), stroke);
        return d;
    }

    private int Dp(int dp) =>
        (int)TypedValue.ApplyDimension(ComplexUnitType.Dip, dp, Resources?.DisplayMetrics);

    private sealed class JsStringCallback(Action<string?> onValue) : Java.Lang.Object, IValueCallback
    {
        public void OnReceiveValue(Java.Lang.Object? value)
        {
            onValue(value?.ToString());
        }
    }

    private sealed class FloatingWebViewClient(FloatingBrowserService owner) : WebViewClient
    {
        public override bool ShouldOverrideUrlLoading(Android.Webkit.WebView? view, IWebResourceRequest? request)
        {
            var url = request?.Url?.ToString();
            if (string.IsNullOrWhiteSpace(url)) return false;

            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            try
            {
                var intent = new Intent(Intent.ActionView, request!.Url);
                intent.AddFlags(ActivityFlags.NewTask);
                owner.StartActivity(intent);
            }
            catch
            {
                // Ignore unsupported custom schemes.
            }
            return true;
        }

        public override void OnPageStarted(Android.Webkit.WebView? view, string? url, Bitmap? favicon)
        {
            base.OnPageStarted(view, url, favicon);
            if (string.IsNullOrWhiteSpace(url)) return;

            owner._currentPageUrl = url;
            CurrentUrl = url;
            if (!owner._urlInput.HasFocus)
                owner._urlInput.Text = url;
            owner._hostText.Text = FloatingBrowserBookmarks.GetDisplayHost(url);
            owner._hostSupportsImport = FloatingBrowserBookmarks.IsFileImportSupportedHost(url);
            owner._pageHasFileInput = false;
            owner.UpdateImportIndicators();
            owner.UpdateStarButton();
            owner._backButton.SetTextColor(view?.CanGoBack() == true ? TextPrimary : TextSecondary);
            owner._forwardButton.SetTextColor(view?.CanGoForward() == true ? TextPrimary : TextSecondary);
        }

        public override void OnPageFinished(Android.Webkit.WebView? view, string? url)
        {
            base.OnPageFinished(view, url);
            owner._progressBar.Visibility = ViewStates.Invisible;
            if (!string.IsNullOrWhiteSpace(url))
            {
                owner._currentPageUrl = url;
                CurrentUrl = url;
                FloatingBrowserBookmarks.SetLastUrl(owner, url);
            }
            owner._backButton.SetTextColor(view?.CanGoBack() == true ? TextPrimary : TextSecondary);
            owner._forwardButton.SetTextColor(view?.CanGoForward() == true ? TextPrimary : TextSecondary);
            if (view != null)
                owner.InjectPageHelpers(view);
        }
    }

    private sealed class FloatingWebChromeClient(FloatingBrowserService owner) : WebChromeClient
    {
        public override void OnProgressChanged(Android.Webkit.WebView? view, int newProgress)
        {
            base.OnProgressChanged(view, newProgress);
            var bar = owner._progressBar;
            if (newProgress >= 100)
            {
                bar.Visibility = ViewStates.Invisible;
                return;
            }
            bar.Visibility = ViewStates.Visible;
            var parentWidth = (bar.Parent as View)?.Width ?? 0;
            if (parentWidth > 0)
            {
                var lp = bar.LayoutParameters;
                if (lp != null)
                {
                    lp.Width = Math.Max(1, parentWidth * newProgress / 100);
                    bar.LayoutParameters = lp;
                }
            }
        }

        public override void OnReceivedTitle(Android.Webkit.WebView? view, string? title)
        {
            base.OnReceivedTitle(view, title);
            if (!string.IsNullOrWhiteSpace(title))
                owner._titleText.Text = title;
        }

        public override bool OnShowFileChooser(
            Android.Webkit.WebView? webView,
            IValueCallback? filePathCallback,
            FileChooserParams? fileChooserParams)
        {
            var acceptTypes = fileChooserParams?.GetAcceptTypes();
            var allowMultiple = fileChooserParams?.Mode == ChromeFileChooserMode.OpenMultiple;
            FloatingFileChooserBridge.OpenForWebView(owner, filePathCallback, acceptTypes, allowMultiple);
            return true;
        }

        public override bool OnJsPrompt(
            Android.Webkit.WebView? view,
            string? url,
            string? message,
            string? defaultValue,
            JsPromptResult? result)
        {
            if (message != null && message.StartsWith(ExportPromptPrefix, StringComparison.Ordinal))
            {
                try
                {
                    var payload = JsonNode.Parse(message[ExportPromptPrefix.Length..]) as JsonObject;
                    var name = payload?["name"]?.GetValue<string>() ?? "freesr-data.json";
                    var mime = payload?["mime"]?.GetValue<string>() ?? "application/octet-stream";
                    var data = payload?["data"]?.GetValue<string>() ?? string.Empty;
                    owner.SaveExportedDataUrl(name, mime, data);
                }
                catch (Exception ex)
                {
                    owner.ShowOverlayToast($"Export failed: {ex.Message}", isError: true);
                }
                result?.Confirm("ok");
                return true;
            }
            return base.OnJsPrompt(view, url, message, defaultValue, result);
        }
    }

    private sealed class FloatingDownloadListener(FloatingBrowserService owner) : Java.Lang.Object, IDownloadListener
    {
        public void OnDownloadStart(
            string? url,
            string? userAgent,
            string? contentDisposition,
            string? mimetype,
            long contentLength)
        {
            if (string.IsNullOrWhiteSpace(url)) return;

            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var name = URLUtil.GuessFileName(url, contentDisposition, mimetype);
                owner.SaveExportedDataUrl(name ?? "export.json", mimetype ?? "application/octet-stream", url);
                return;
            }

            if (url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
            {
                owner.ShowOverlayToast("Tap the page's Export button to save blob files.");
                return;
            }

            try
            {
                var guessed = URLUtil.GuessFileName(url, contentDisposition, mimetype);
                var safeName = FloatingBrowserBookmarks.SanitizeFileName(guessed, "download.bin");
                var request = new DownloadManager.Request(Android.Net.Uri.Parse(url));
                request.SetMimeType(mimetype);
                request.SetTitle(safeName);
                request.SetDescription("Downloading from Floating Browser");
                request.SetNotificationVisibility(DownloadVisibility.VisibleNotifyCompleted);
                request.SetDestinationInExternalPublicDir(Android.OS.Environment.DirectoryDownloads, safeName);
                if (!string.IsNullOrEmpty(userAgent))
                    request.AddRequestHeader("User-Agent", userAgent);
                var cookie = CookieManager.Instance?.GetCookie(url);
                if (!string.IsNullOrEmpty(cookie))
                    request.AddRequestHeader("Cookie", cookie);

                var dm = owner.GetSystemService(DownloadService) as DownloadManager;
                dm?.Enqueue(request);
                owner.ShowOverlayToast($"Downloading {safeName}...");
            }
            catch (Exception ex)
            {
                owner.ShowOverlayToast($"Download failed: {ex.Message}", isError: true);
            }
        }
    }

    private sealed class WindowDragListener(FloatingBrowserService owner) : Java.Lang.Object, View.IOnTouchListener
    {
        private int _startX;
        private int _startY;
        private float _touchX;
        private float _touchY;

        public bool OnTouch(View? v, MotionEvent? e)
        {
            if (e == null || owner._layoutParams == null || owner._windowManager == null || !owner._viewAdded)
                return false;

            switch (e.ActionMasked)
            {
                case MotionEventActions.Down:
                    _startX = owner._layoutParams.X;
                    _startY = owner._layoutParams.Y;
                    _touchX = e.RawX;
                    _touchY = e.RawY;
                    return true;

                case MotionEventActions.Move:
                    var (sw, sh) = owner.GetScreenSize();
                    var nx = _startX + (int)(e.RawX - _touchX);
                    var ny = _startY + (int)(e.RawY - _touchY);
                    owner._expandedX = Math.Clamp(nx, 0, Math.Max(0, sw - owner._expandedW));
                    owner._expandedY = Math.Clamp(ny, 0, Math.Max(0, sh - owner.Dp(48)));
                    owner._layoutParams.X = owner._expandedX;
                    owner._layoutParams.Y = owner._expandedY;
                    try { owner._windowManager.UpdateViewLayout(owner._rootContainer, owner._layoutParams); }
                    catch { /* ignore */ }
                    return true;

                default:
                    return false;
            }
        }
    }

    private sealed class WindowResizeListener(FloatingBrowserService owner) : Java.Lang.Object, View.IOnTouchListener
    {
        private int _startW;
        private int _startH;
        private float _touchX;
        private float _touchY;

        public bool OnTouch(View? v, MotionEvent? e)
        {
            if (e == null) return false;
            switch (e.ActionMasked)
            {
                case MotionEventActions.Down:
                    _startW = owner._expandedW;
                    _startH = owner._expandedH;
                    _touchX = e.RawX;
                    _touchY = e.RawY;
                    return true;

                case MotionEventActions.Move:
                    owner.ApplyWindowSize(
                        _startW + (int)(e.RawX - _touchX),
                        _startH + (int)(e.RawY - _touchY));
                    return true;

                default:
                    return false;
            }
        }
    }

    private sealed class BubbleDragListener(FloatingBrowserService owner) : Java.Lang.Object, View.IOnTouchListener
    {
        private int _startX;
        private int _startY;
        private float _touchX;
        private float _touchY;
        private bool _moved;

        public bool OnTouch(View? v, MotionEvent? e)
        {
            if (e == null || owner._layoutParams == null || owner._windowManager == null || !owner._viewAdded)
                return false;

            var slop = ViewConfiguration.Get(owner)?.ScaledTouchSlop ?? owner.Dp(8);
            switch (e.ActionMasked)
            {
                case MotionEventActions.Down:
                    _startX = owner._layoutParams.X;
                    _startY = owner._layoutParams.Y;
                    _touchX = e.RawX;
                    _touchY = e.RawY;
                    _moved = false;
                    return true;

                case MotionEventActions.Move:
                    var dx = e.RawX - _touchX;
                    var dy = e.RawY - _touchY;
                    if (Math.Abs(dx) > slop || Math.Abs(dy) > slop)
                        _moved = true;

                    var (sw, sh) = owner.GetScreenSize();
                    owner._bubbleX = Math.Clamp(_startX + (int)dx, owner.Dp(4), Math.Max(owner.Dp(4), sw - owner.Dp(58)));
                    owner._bubbleY = Math.Clamp(_startY + (int)dy, owner.Dp(24), Math.Max(owner.Dp(24), sh - owner.Dp(72)));
                    owner._layoutParams.X = owner._bubbleX;
                    owner._layoutParams.Y = owner._bubbleY;
                    try { owner._windowManager.UpdateViewLayout(owner._rootContainer, owner._layoutParams); }
                    catch { /* ignore */ }
                    return true;

                case MotionEventActions.Up:
                    if (!_moved)
                    {
                        owner.SetExpanded(true);
                    }
                    else
                    {
                        var (screenW, _) = owner.GetScreenSize();
                        owner._bubbleX = (owner._bubbleX + owner.Dp(27)) < (screenW / 2)
                            ? owner.Dp(8)
                            : Math.Max(owner.Dp(8), screenW - owner.Dp(62));
                        owner._layoutParams.X = owner._bubbleX;
                        try { owner._windowManager.UpdateViewLayout(owner._rootContainer, owner._layoutParams); }
                        catch { /* ignore */ }
                    }
                    return true;

                default:
                    return false;
            }
        }
    }
}
