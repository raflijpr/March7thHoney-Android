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
    public const string ActionRefreshStyle = "dev.march7th.honey.android.floating.REFRESH_STYLE";
    public const string ExtraUrl = "url";

    private const string ChannelId = "march7th_floating_browser_channel";
    private const int NotificationId = 4702;
    private const string ExportPromptPrefix = "__m7_save_export__:";
    private const long MaxDirectImportBytes = 10 * 1024 * 1024;
    private const long MaxJsInjectBytes = 8 * 1024 * 1024;
    private const int MaxExportBytes = 25 * 1024 * 1024;

    // Liquid Glass palette
    private static readonly Color BgColor = Color.ParseColor("#0B0F18");
    private static readonly Color GlassGradStart = Color.ParseColor("#3DFFFFFF");
    private static readonly Color GlassGradMid = Color.ParseColor("#21D2E8FF");
    private static readonly Color GlassGradEnd = Color.ParseColor("#2EF0D7FF");
    private static readonly Color GlassSheenTop = Color.ParseColor("#40FFFFFF");
    private static readonly Color GlassSheenMid = Color.ParseColor("#0CFFFFFF");
    private static readonly Color GlassBorder = Color.ParseColor("#8AFFFFFF");
    private static readonly Color GlassBorderSoft = Color.ParseColor("#57FFFFFF");
    private static readonly Color GlassDivider = Color.ParseColor("#33FFFFFF");
    private static readonly Color GlassSurface = Color.ParseColor("#2EFFFFFF");
    private static readonly Color GlassSurfaceSubtle = Color.ParseColor("#24FFFFFF");
    private static readonly Color GlassFooterBg = Color.ParseColor("#14FFFFFF");
    private static readonly Color GlassInputBg = Color.ParseColor("#3D0C1222");
    private static readonly Color GlassCardStart = Color.ParseColor("#B8202C4E");
    private static readonly Color GlassCardEnd = Color.ParseColor("#CC101830");
    private static readonly Color GlassOptionBg = Color.ParseColor("#24FFFFFF");
    private static readonly Color ImportGradStart = Color.ParseColor("#6B5EF0DA");
    private static readonly Color ImportGradEnd = Color.ParseColor("#5C38B2F8");
    private static readonly Color ImportBorder = Color.ParseColor("#85FFFFFF");
    private static readonly Color TabActiveStart = Color.ParseColor("#EBFFFFFF");
    private static readonly Color TabActiveEnd = Color.ParseColor("#C7DCF0FF");
    private static readonly Color TabActiveText = Color.ParseColor("#0C2342");
    private static readonly Color ConnectGradStart = Color.ParseColor("#E091E8FF");
    private static readonly Color ConnectGradEnd = Color.ParseColor("#D648A2FF");
    private static readonly Color ConnectText = Color.ParseColor("#06214A");
    private static readonly Color GoBtnStart = Color.ParseColor("#E687D6FF");
    private static readonly Color GoBtnEnd = Color.ParseColor("#D12E8EFF");
    private static readonly Color GoBtnText = Color.ParseColor("#072149");
    private static readonly Color BubbleGlassBg = Color.ParseColor("#38FFFFFF");
    private static readonly Color BubbleGlassBorder = Color.ParseColor("#BDFFFFFF");
    private static readonly Color WebViewFrameBorder = Color.ParseColor("#38FFFFFF");
    private static readonly Color DotRed = Color.ParseColor("#FF5E65");
    private static readonly Color DotYellow = Color.ParseColor("#FFD04B");
    private static readonly Color DotGreen = Color.ParseColor("#4BD879");
    private static readonly Color AccentCyan = Color.ParseColor("#8BE7FF");
    private static readonly Color GreenColor = Color.ParseColor("#70ED91");
    private static readonly Color SupportedBg = Color.ParseColor("#4732DCA0");
    private static readonly Color SupportedBorder = Color.ParseColor("#73AAFFDC");
    private static readonly Color SupportedText = Color.ParseColor("#C6FFE4");
    private static readonly Color AmberColor = Color.ParseColor("#FFD966");
    private static readonly Color TextPrimary = Color.ParseColor("#FFFFFF");
    private static readonly Color TextSecondary = Color.ParseColor("#D1FFFFFF");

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
    private ImageView _bubbleIcon = null!;
    private View _bubbleGloss = null!;
    private View _bubbleImportDot = null!;
    private FrameLayout _windowFrame = null!;

    // Window header
    private View[] _trafficDots = null!;
    private TextView _titleText = null!;
    private TextView _hostText = null!;
    private Button _importButton = null!;
    private Button _opacityButton = null!;
    private Button _sizeButton = null!;
    private Button _minButton = null!;
    private Button _closeButton = null!;

    // Navigation & bookmarks
    private Button _backButton = null!;
    private Button _forwardButton = null!;
    private Button _reloadButton = null!;
    private LinearLayout _addressBox = null!;
    private Button _starButton = null!;
    private Button _goButton = null!;
    private TextView _lockIconText = null!;
    private EditText _urlInput = null!;
    private LinearLayout _bookmarksRow = null!;
    private View _progressBar = null!;
    private Android.Webkit.WebView _webView = null!;

    // In-overlay import sheet & status bar
    private FrameLayout _importSheetOverlay = null!;
    private TextView _importSheetHostText = null!;
    private Button[] _sheetSizeButtons = null!;
    private TextView _overlayToastText = null!;
    private View _statusDot = null!;
    private TextView _importStatusText = null!;
    private TextView _sizeLabelText = null!;
    private TextView _resizeHandle = null!;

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
    private int _bubbleSizeDp = 56;
    private int _buttonSizePreset = FloatingBrowserBookmarks.DefaultButtonSizePreset;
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
        _buttonSizePreset = FloatingBrowserBookmarks.GetButtonSizePreset(this);
        _bubbleSizeDp = FloatingBrowserBookmarks.GetButtonSizeSpec(_buttonSizePreset).BubbleDp;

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

            case ActionRefreshStyle:
                ApplyButtonSizePreset(FloatingBrowserBookmarks.GetButtonSizePreset(this), persist: false, showToast: false);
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
        var spec = FloatingBrowserBookmarks.GetButtonSizeSpec(_buttonSizePreset);
        _bubbleSizeDp = spec.BubbleDp;

        _expandedW = savedW > Dp(240)
            ? Math.Clamp(savedW, Dp(250), screenW - Dp(12))
            : Math.Clamp((int)(screenW * 0.92f), Dp(280), Dp(560));
        _expandedH = savedH > Dp(260)
            ? Math.Clamp(savedH, Dp(260), screenH - Dp(64))
            : Math.Clamp((int)(screenH * 0.62f), Dp(340), Dp(720));
        _expandedX = Math.Max(Dp(6), (screenW - _expandedW) / 2);
        _expandedY = Math.Clamp((screenH - _expandedH) / 3, Dp(36), Math.Max(Dp(36), screenH - _expandedH - Dp(16)));
        _bubbleX = Math.Max(Dp(8), screenW - Dp(_bubbleSizeDp + 8));
        _bubbleY = Math.Clamp(screenH / 3, Dp(64), Math.Max(Dp(64), screenH - Dp(_bubbleSizeDp + 40)));

        _rootContainer = new FrameLayout(this);

        // Collapsed refractive Liquid Glass bubble
        _bubbleView = new FrameLayout(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(Dp(_bubbleSizeDp), Dp(_bubbleSizeDp)),
            Visibility = ViewStates.Gone,
            Background = MakeLiquidGlassBubbleDrawable()
        };

        var bubbleIconLp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);
        bubbleIconLp.SetMargins(Dp(3), Dp(3), Dp(3), Dp(3));
        _bubbleIcon = new ImageView(this)
        {
            LayoutParameters = bubbleIconLp
        };
        _bubbleIcon.SetScaleType(ImageView.ScaleType.FitCenter);
        _bubbleIcon.SetImageResource(Resource.Drawable.ic_floating_bubble);
        _bubbleView.AddView(_bubbleIcon);

        // Glossy top crescent highlight over the bubble icon
        _bubbleGloss = new View(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(Math.Max(14, _bubbleSizeDp / 2)), GravityFlags.Top),
            Background = MakeVerticalGradientDrawable(
                [Color.ParseColor("#70FFFFFF").ToArgb(), Color.ParseColor("#14FFFFFF").ToArgb(), Color.Transparent.ToArgb()],
                99)
        };
        var bubbleGlossLp = (FrameLayout.LayoutParams)_bubbleGloss.LayoutParameters!;
        bubbleGlossLp.SetMargins(Dp(6), Dp(2), Dp(6), 0);
        _bubbleView.AddView(_bubbleGloss);

        _bubbleImportDot = new View(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(Dp(13), Dp(13), GravityFlags.Top | GravityFlags.End),
            Background = MakeRoundedDrawable(GreenColor, Color.ParseColor("#E0FFFFFF"), 99, 2),
            Visibility = ViewStates.Gone
        };
        _bubbleView.AddView(_bubbleImportDot);
        _bubbleView.SetOnTouchListener(new BubbleDragListener(this));
        _rootContainer.AddView(_bubbleView);

        // Expanded Liquid Glass browser window
        _windowFrame = new FrameLayout(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent),
            Background = MakeLiquidGlassWindowDrawable(28)
        };
        _windowFrame.ClipToOutline = true;
        _windowFrame.Alpha = _currentOpacity;

        // Prismatic thin caustic highlight along top curved edge
        var topRim = new View(this)
        {
            Background = MakeHorizontalGradientDrawable(
            [
                Color.Transparent.ToArgb(),
                Color.ParseColor("#D8FFFFFF").ToArgb(),
                Color.ParseColor("#C8A5F3FC").ToArgb(),
                Color.ParseColor("#B8F0ABFC").ToArgb(),
                Color.Transparent.ToArgb()
            ])
        };
        var topRimLp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Dp(1)), GravityFlags.Top);
        topRimLp.SetMargins(Dp(18), 0, Dp(18), 0);
        _windowFrame.AddView(topRim, topRimLp);

        var windowCol = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };

        // Topbar / drag bar with glossy traffic-light dots
        var headerBar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        headerBar.SetPadding(Dp(14), Dp(10), Dp(10), Dp(10));
        headerBar.SetGravity(GravityFlags.CenterVertical);
        headerBar.SetOnTouchListener(new WindowDragListener(this));

        var dotsRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        dotsRow.SetGravity(GravityFlags.CenterVertical);
        dotsRow.SetPadding(0, 0, Dp(10), 0);
        var redDot = MakeTrafficDot(DotRed, spec.DotDp, () => StopSelf());
        var yellowDot = MakeTrafficDot(DotYellow, spec.DotDp, () => SetExpanded(false));
        var greenDot = MakeTrafficDot(DotGreen, spec.DotDp, () => CycleWindowSize(), addRightMargin: false);
        _trafficDots = [redDot, yellowDot, greenDot];
        dotsRow.AddView(redDot);
        dotsRow.AddView(yellowDot);
        dotsRow.AddView(greenDot);
        headerBar.AddView(dotsRow);

        var titleCol = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        };
        _titleText = new TextView(this) { Text = "SRTools — FreeSR Editor", TextSize = 12.5f };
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

        _importButton = MakeImportPillButton("⇧ Import", active: true);
        _importButton.Click += (_, _) => OpenImportSheet();
        var importLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(spec.IconDp));
        importLp.RightMargin = Dp(5);
        headerBar.AddView(_importButton, importLp);

        _opacityButton = MakeGlassIconButton("●", TextPrimary, spec.IconTextSp);
        _opacityButton.Click += (_, _) => CycleOpacity();
        headerBar.AddView(_opacityButton, MakeIconLp(spec.IconDp, 4));

        _sizeButton = MakeGlassIconButton("／", TextPrimary, spec.IconTextSp);
        _sizeButton.Click += (_, _) => CycleWindowSize();
        headerBar.AddView(_sizeButton, MakeIconLp(spec.IconDp, 4));

        _minButton = MakeGlassIconButton("−", TextPrimary, spec.IconTextSp);
        _minButton.Click += (_, _) => SetExpanded(false);
        headerBar.AddView(_minButton, MakeIconLp(spec.IconDp, 4));

        _closeButton = MakeGlassIconButton("×", TextPrimary, spec.IconTextSp);
        _closeButton.Click += (_, _) => StopSelf();
        headerBar.AddView(_closeButton, new LinearLayout.LayoutParams(Dp(spec.IconDp), Dp(spec.IconDp)));

        windowCol.AddView(headerBar);
        windowCol.AddView(MakeDivider());

        // Navigation & capsule address bar
        var navBar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        navBar.SetPadding(Dp(10), Dp(8), Dp(10), Dp(7));
        navBar.SetGravity(GravityFlags.CenterVertical);

        _backButton = MakeGlassIconButton("‹", TextPrimary, spec.IconTextSp);
        _backButton.Click += (_, _) => { if (_webView.CanGoBack()) _webView.GoBack(); };
        navBar.AddView(_backButton, MakeIconLp(spec.IconDp, 5));

        _forwardButton = MakeGlassIconButton("›", TextSecondary, spec.IconTextSp);
        _forwardButton.Click += (_, _) => { if (_webView.CanGoForward()) _webView.GoForward(); };
        navBar.AddView(_forwardButton, MakeIconLp(spec.IconDp, 5));

        _reloadButton = MakeGlassIconButton("↻", TextPrimary, spec.IconTextSp);
        _reloadButton.Click += (_, _) => _webView.Reload();
        navBar.AddView(_reloadButton, MakeIconLp(spec.IconDp, 6));

        _addressBox = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            Background = MakeRoundedDrawable(GlassInputBg, GlassBorderSoft, 99, 1)
        };
        _addressBox.SetGravity(GravityFlags.CenterVertical);
        _addressBox.SetPadding(Dp(10), 0, Dp(8), 0);

        _lockIconText = new TextView(this) { Text = "🔒", TextSize = 10f };
        _lockIconText.SetPadding(0, 0, Dp(4), 0);
        _addressBox.AddView(_lockIconText);

        _urlInput = new EditText(this)
        {
            Text = FloatingBrowserBookmarks.DefaultUrl,
            Hint = "https://srtools.punklorde.org or any URL",
            TextSize = 11f,
            InputType = InputTypes.ClassText | InputTypes.TextVariationUri,
            ImeOptions = ImeAction.Go,
            Background = null
        };
        _urlInput.SetSingleLine(true);
        _urlInput.SetTextColor(Color.ParseColor("#F5F7FF"));
        _urlInput.SetHintTextColor(Color.ParseColor("#99FFFFFF"));
        _urlInput.SetPadding(0, Dp(4), 0, Dp(4));
        _urlInput.EditorAction += (_, e) =>
        {
            if (e.ActionId is ImeAction.Go or ImeAction.Done or ImeAction.Search)
                NavigateFromAddressBar();
        };
        _addressBox.AddView(_urlInput, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1f));

        var urlLp = new LinearLayout.LayoutParams(0, Dp(Math.Max(30, spec.IconDp + 2)), 1f);
        urlLp.RightMargin = Dp(6);
        navBar.AddView(_addressBox, urlLp);

        _starButton = MakeGlassIconButton("☆", AmberColor, spec.IconTextSp);
        _starButton.Click += (_, _) => ToggleBookmarkForCurrentUrl();
        navBar.AddView(_starButton, MakeIconLp(spec.IconDp, 5));

        _goButton = new Button(this)
        {
            Text = "Go",
            TextSize = spec.PillTextSp,
            Background = MakeVerticalGradientDrawable([GoBtnStart.ToArgb(), GoBtnEnd.ToArgb()], 99, GlassBorderSoft, 1)
        };
        _goButton.SetAllCaps(false);
        _goButton.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _goButton.SetTextColor(GoBtnText);
        _goButton.SetPadding(Dp(spec.PillPadXDp), 0, Dp(spec.PillPadXDp), 0);
        _goButton.SetMinimumWidth(0);
        _goButton.SetMinimumHeight(0);
        _goButton.Click += (_, _) => NavigateFromAddressBar();
        navBar.AddView(_goButton, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(spec.IconDp)));

        windowCol.AddView(navBar);

        // Capsule tabs / bookmarks strip
        var bmScroll = new HorizontalScrollView(this)
        {
            HorizontalScrollBarEnabled = false,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        bmScroll.SetPadding(Dp(10), Dp(1), Dp(10), Dp(8));

        _bookmarksRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        bmScroll.AddView(_bookmarksRow);
        windowCol.AddView(bmScroll);

        // Progress bar
        var progressTrack = new FrameLayout(this);
        var progressTrackLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(2));
        progressTrackLp.SetMargins(Dp(12), 0, Dp(12), Dp(5));
        progressTrack.Background = MakeRoundedDrawable(Color.ParseColor("#20FFFFFF"), Color.Transparent, 99, 0);
        _progressBar = new View(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent),
            Visibility = ViewStates.Invisible,
            Background = MakeHorizontalGradientDrawable([AccentCyan.ToArgb(), TextPrimary.ToArgb()])
        };
        progressTrack.AddView(_progressBar);
        windowCol.AddView(progressTrack, progressTrackLp);

        // Inset rounded WebView bezel so Liquid Glass visibly wraps page content
        var webViewShell = new FrameLayout(this)
        {
            Background = MakeRoundedDrawable(BgColor, WebViewFrameBorder, 18, 1),
            ClipToOutline = true
        };
        var webShellLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f);
        webShellLp.SetMargins(Dp(8), 0, Dp(8), 0);

        _webView = new Android.Webkit.WebView(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };
        ConfigureWebView(_webView);
        webViewShell.AddView(_webView);
        windowCol.AddView(webViewShell, webShellLp);

        // Footer status bar + resize handle
        var bottomBar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        bottomBar.SetBackgroundColor(GlassFooterBg);
        bottomBar.SetPadding(Dp(14), Dp(7), Dp(8), Dp(7));
        bottomBar.SetGravity(GravityFlags.CenterVertical);

        _statusDot = new View(this)
        {
            Background = MakeRoundedDrawable(GreenColor, Color.Transparent, 99, 0)
        };
        var statusDotLp = new LinearLayout.LayoutParams(Dp(8), Dp(8));
        statusDotLp.RightMargin = Dp(6);
        bottomBar.AddView(_statusDot, statusDotLp);

        _importStatusText = new TextView(this) { Text = "File import ready", TextSize = 10.5f };
        _importStatusText.SetSingleLine(true);
        _importStatusText.Ellipsize = TextUtils.TruncateAt.End;
        _importStatusText.SetTextColor(TextSecondary);
        bottomBar.AddView(_importStatusText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        _sizeLabelText = new TextView(this) { Text = "", TextSize = 10f };
        _sizeLabelText.SetTextColor(TextSecondary);
        _sizeLabelText.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        _sizeLabelText.SetPadding(Dp(6), 0, Dp(6), 0);
        bottomBar.AddView(_sizeLabelText);

        _resizeHandle = new TextView(this) { Text = "◢", TextSize = Math.Max(14f, spec.IconTextSp + 1.5f), Gravity = GravityFlags.Center };
        _resizeHandle.SetTextColor(Color.ParseColor("#E0FFFFFF"));
        _resizeHandle.SetPadding(Dp(6), 0, Dp(6), 0);
        _resizeHandle.SetOnTouchListener(new WindowResizeListener(this));
        bottomBar.AddView(_resizeHandle);

        windowCol.AddView(bottomBar);
        _windowFrame.AddView(windowCol);

        // Inline liquid glass toast pill inside window
        _overlayToastText = new TextView(this)
        {
            TextSize = 11f,
            Gravity = GravityFlags.Center,
            Visibility = ViewStates.Gone,
            Background = MakeRoundedDrawable(Color.ParseColor("#C7125C56"), Color.ParseColor("#9E91FFC8"), 99, 1)
        };
        _overlayToastText.SetTextColor(Color.ParseColor("#D8FFEC"));
        _overlayToastText.SetPadding(Dp(14), Dp(7), Dp(14), Dp(7));
        var toastLp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom);
        toastLp.SetMargins(Dp(14), 0, Dp(14), Dp(38));
        _windowFrame.AddView(_overlayToastText, toastLp);

        // In-overlay File Import & Settings Sheet (avoids AlertDialog WindowManager tokens from a Service)
        _importSheetOverlay = BuildImportSheet();
        _windowFrame.AddView(_importSheetOverlay);

        _rootContainer.AddView(_windowFrame);
        ApplyButtonSizePreset(_buttonSizePreset, persist: false, showToast: false);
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
        backdrop.SetBackgroundColor(Color.ParseColor("#57080E1E"));
        backdrop.Click += (_, _) => backdrop.Visibility = ViewStates.Gone;

        var card = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom),
            Background = MakeGradientDrawable([GlassCardStart.ToArgb(), GlassCardEnd.ToArgb()], GlassBorder, 26, 1),
            Clickable = true
        };
        var cardLp = (FrameLayout.LayoutParams)card.LayoutParameters!;
        cardLp.SetMargins(Dp(10), Dp(10), Dp(10), Dp(10));
        card.SetPadding(Dp(14), Dp(10), Dp(14), Dp(14));

        // Grabber pill
        var grabber = new View(this)
        {
            Background = MakeRoundedDrawable(Color.ParseColor("#66FFFFFF"), Color.Transparent, 99, 0)
        };
        var grabberLp = new LinearLayout.LayoutParams(Dp(36), Dp(4));
        grabberLp.Gravity = GravityFlags.CenterHorizontal;
        grabberLp.BottomMargin = Dp(10);
        card.AddView(grabber, grabberLp);

        var header = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        header.SetGravity(GravityFlags.CenterVertical);
        _importSheetHostText = new TextView(this) { Text = "SRTools Data Manager", TextSize = 13f };
        _importSheetHostText.SetTextColor(TextPrimary);
        _importSheetHostText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        header.AddView(_importSheetHostText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        var badge = new TextView(this)
        {
            Text = "Supported",
            TextSize = 10f,
            Background = MakeRoundedDrawable(SupportedBg, SupportedBorder, 99, 1)
        };
        badge.SetTextColor(SupportedText);
        badge.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        badge.SetPadding(Dp(9), Dp(3), Dp(9), Dp(3));
        var badgeLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        badgeLp.RightMargin = Dp(6);
        header.AddView(badge, badgeLp);

        var dismissBtn = MakeGlassIconButton("×", TextPrimary, 12.5f);
        dismissBtn.Click += (_, _) => backdrop.Visibility = ViewStates.Gone;
        header.AddView(dismissBtn, new LinearLayout.LayoutParams(Dp(26), Dp(26)));
        card.AddView(header);

        var hint = new TextView(this)
        {
            Text = "Pick a file for the active website, import a FreeSR JSON to your local server, or adjust button size.",
            TextSize = 10.5f
        };
        hint.SetTextColor(TextSecondary);
        hint.SetPadding(0, Dp(5), 0, Dp(9));
        card.AddView(hint);

        // Button Size selector row (S / M / L / XL)
        var sizeSettingCard = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            Background = MakeRoundedDrawable(GlassOptionBg, GlassBorderSoft, 17, 1)
        };
        sizeSettingCard.SetGravity(GravityFlags.CenterVertical);
        sizeSettingCard.SetPadding(Dp(12), Dp(7), Dp(8), Dp(7));
        var sizeRowLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        sizeRowLp.BottomMargin = Dp(8);

        var sizeLabel = new TextView(this) { Text = "Button Size", TextSize = 11.5f };
        sizeLabel.SetTextColor(TextPrimary);
        sizeLabel.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        sizeSettingCard.AddView(sizeLabel, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        var labels = new[] { "S", "M", "L", "XL" };
        _sheetSizeButtons = new Button[labels.Length];
        for (var i = 0; i < labels.Length; i++)
        {
            var presetIndex = i;
            var btn = new Button(this)
            {
                Text = labels[i],
                TextSize = 10.5f
            };
            btn.SetAllCaps(false);
            btn.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            btn.SetPadding(0, 0, 0, 0);
            btn.SetMinimumWidth(0);
            btn.SetMinimumHeight(0);
            btn.Click += (_, _) => ApplyButtonSizePreset(presetIndex, persist: true, showToast: true);
            _sheetSizeButtons[i] = btn;
            var lp = new LinearLayout.LayoutParams(Dp(34), Dp(26));
            if (i < labels.Length - 1) lp.RightMargin = Dp(4);
            sizeSettingCard.AddView(btn, lp);
        }
        card.AddView(sizeSettingCard, sizeRowLp);

        card.AddView(MakeSheetOption(
            "⇩ Import File to Website",
            "Select .json, .zip, .txt, images, or any file and attach it to the page's <input type=\"file\">.",
            MakeRoundedDrawable(GlassOptionBg, GlassBorderSoft, 17, 1),
            TextPrimary,
            TextSecondary,
            () =>
            {
                backdrop.Visibility = ViewStates.Gone;
                LaunchDirectWebsiteFileImport();
            }));

        card.AddView(MakeSheetOption(
            "🔗 Connect & Import FreeSR JSON → Local Server",
            $"POSTs selected JSON to http://127.0.0.1:{_localPort}/sr-tools (UID {ResolveLocalUid()}).",
            MakeGradientDrawable([ConnectGradStart.ToArgb(), ConnectGradEnd.ToArgb()], GlassBorderSoft, 17, 1),
            ConnectText,
            Color.ParseColor("#CC06214A"),
            () =>
            {
                backdrop.Visibility = ViewStates.Gone;
                LaunchDirectServerJsonImport();
            }));

        card.AddView(MakeSheetOption(
            "☆ Save / Remove Bookmark",
            "Pin or remove the current website from your pill tabs.",
            MakeRoundedDrawable(GlassOptionBg, GlassBorderSoft, 17, 1),
            AmberColor,
            TextSecondary,
            () =>
            {
                backdrop.Visibility = ViewStates.Gone;
                ToggleBookmarkForCurrentUrl();
            }));

        card.AddView(MakeSheetOption(
            "↗ Open in External Browser",
            "Launch the current page in your default Android browser.",
            MakeRoundedDrawable(GlassOptionBg, GlassBorderSoft, 17, 1),
            TextPrimary,
            TextSecondary,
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
        Drawable background,
        Color titleColor,
        Color subtitleColor,
        Action onClick)
    {
        var item = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Background = background,
            Clickable = true
        };
        item.SetPadding(Dp(12), Dp(9), Dp(12), Dp(9));
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        lp.BottomMargin = Dp(7);
        item.LayoutParameters = lp;

        var titleView = new TextView(this) { Text = title, TextSize = 11.5f };
        titleView.SetTextColor(titleColor);
        titleView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        var subView = new TextView(this) { Text = subtitle, TextSize = 10f };
        subView.SetTextColor(subtitleColor);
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
            _isExpanded ? _expandedW : Dp(_bubbleSizeDp),
            _isExpanded ? _expandedH : Dp(_bubbleSizeDp),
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
                _layoutParams.Width = Dp(_bubbleSizeDp);
                _layoutParams.Height = Dp(_bubbleSizeDp);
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
        UpdateLockIcon(normalized);
        _hostText.Text = FloatingBrowserBookmarks.GetDisplayHost(normalized);
        _importSheetHostText.Text = $"Data Manager — {FloatingBrowserBookmarks.GetDisplayHost(normalized)}";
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
        var spec = FloatingBrowserBookmarks.GetButtonSizeSpec(_buttonSizePreset);
        var bookmarks = FloatingBrowserBookmarks.GetAllBookmarks(this, _localPort);
        foreach (var bm in bookmarks)
        {
            var isActive = string.Equals(_currentPageUrl, bm.Url, StringComparison.OrdinalIgnoreCase)
                           || string.Equals(FloatingBrowserBookmarks.GetDisplayHost(_currentPageUrl),
                               FloatingBrowserBookmarks.GetDisplayHost(bm.Url),
                               StringComparison.OrdinalIgnoreCase) && _currentPageUrl.StartsWith(bm.Url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

            var chip = new TextView(this)
            {
                Text = bm.Label,
                TextSize = spec.PillTextSp,
                Background = isActive
                    ? MakeVerticalGradientDrawable([TabActiveStart.ToArgb(), TabActiveEnd.ToArgb()], 99, Color.ParseColor("#8CFFFFFF"), 1)
                    : MakeRoundedDrawable(GlassSurfaceSubtle, GlassBorderSoft, 99, 1)
            };
            chip.SetTextColor(isActive ? TabActiveText : TextPrimary);
            chip.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            chip.SetPadding(Dp(spec.PillPadXDp), Dp(spec.PillPadYDp), Dp(spec.PillPadXDp), Dp(spec.PillPadYDp));
            var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
            lp.RightMargin = Dp(6);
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

    private void UpdateLockIcon(string? url)
    {
        var isHttps = url?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true;
        _lockIconText.Text = isHttps ? "🔒" : "🌐";
    }

    private void UpdateImportIndicators()
    {
        var host = FloatingBrowserBookmarks.GetDisplayHost(_currentPageUrl);
        var active = _hostSupportsImport || _pageHasFileInput;
        if (active)
        {
            _importButton.Text = "⇧ Import";
            _importButton.SetTextColor(TextPrimary);
            _importButton.Background = MakeGradientDrawable(
                [ImportGradStart.ToArgb(), ImportGradEnd.ToArgb()],
                ImportBorder,
                99,
                1);
            _statusDot.Background = MakeRoundedDrawable(GreenColor, Color.Transparent, 99, 0);
            _importStatusText.Text = _pageHasFileInput
                ? $"File import detected · {host}"
                : $"File import ready · {host}";
            _importStatusText.SetTextColor(TextSecondary);
            _bubbleImportDot.Visibility = ViewStates.Visible;
        }
        else
        {
            _importButton.Text = "Import";
            _importButton.SetTextColor(Color.ParseColor("#CCFFFFFF"));
            _importButton.Background = MakeRoundedDrawable(GlassSurface, GlassBorderSoft, 99, 1);
            _statusDot.Background = MakeRoundedDrawable(Color.ParseColor("#73FFFFFF"), Color.Transparent, 99, 0);
            _importStatusText.Text = $"Standard site · {host}";
            _importStatusText.SetTextColor(Color.ParseColor("#A8FFFFFF"));
            _bubbleImportDot.Visibility = ViewStates.Gone;
        }
    }

    private void OpenImportSheet()
    {
        _importSheetHostText.Text = $"Data Manager — {FloatingBrowserBookmarks.GetDisplayHost(_currentPageUrl)}";
        UpdateSheetSizeButtons();
        _importSheetOverlay.Visibility = ViewStates.Visible;
    }

    private void ApplyButtonSizePreset(int preset, bool persist, bool showToast)
    {
        _buttonSizePreset = Math.Clamp(preset, FloatingBrowserBookmarks.ButtonSizeSmall, FloatingBrowserBookmarks.ButtonSizeExtraLarge);
        if (persist)
            FloatingBrowserBookmarks.SetButtonSizePreset(this, _buttonSizePreset);

        var spec = FloatingBrowserBookmarks.GetButtonSizeSpec(_buttonSizePreset);
        _bubbleSizeDp = spec.BubbleDp;

        // Traffic-light dots
        for (var i = 0; i < _trafficDots.Length; i++)
        {
            var lp = _trafficDots[i].LayoutParameters as LinearLayout.LayoutParams;
            if (lp != null)
            {
                lp.Width = Dp(spec.DotDp);
                lp.Height = Dp(spec.DotDp);
                lp.RightMargin = i < _trafficDots.Length - 1 ? Dp(Math.Max(4, spec.DotDp / 2)) : 0;
                _trafficDots[i].LayoutParameters = lp;
            }
        }

        // Icon buttons
        ApplyIconButtonSize(_opacityButton, spec.IconDp, spec.IconTextSp, 4);
        ApplyIconButtonSize(_sizeButton, spec.IconDp, spec.IconTextSp, 4);
        ApplyIconButtonSize(_minButton, spec.IconDp, spec.IconTextSp, 4);
        ApplyIconButtonSize(_closeButton, spec.IconDp, spec.IconTextSp, 0);
        ApplyIconButtonSize(_backButton, spec.IconDp, spec.IconTextSp, 5);
        ApplyIconButtonSize(_forwardButton, spec.IconDp, spec.IconTextSp, 5);
        ApplyIconButtonSize(_reloadButton, spec.IconDp, spec.IconTextSp, 6);
        ApplyIconButtonSize(_starButton, spec.IconDp, spec.IconTextSp, 5);

        // Import & Go pills + address bar height
        if (_importButton.LayoutParameters is LinearLayout.LayoutParams importLp)
        {
            importLp.Height = Dp(spec.IconDp);
            _importButton.LayoutParameters = importLp;
        }
        _importButton.SetTextSize(ComplexUnitType.Sp, spec.PillTextSp);
        _importButton.SetPadding(Dp(spec.PillPadXDp - 2), 0, Dp(spec.PillPadXDp - 2), 0);

        if (_goButton.LayoutParameters is LinearLayout.LayoutParams goLp)
        {
            goLp.Height = Dp(spec.IconDp);
            _goButton.LayoutParameters = goLp;
        }
        _goButton.SetTextSize(ComplexUnitType.Sp, spec.PillTextSp);
        _goButton.SetPadding(Dp(spec.PillPadXDp), 0, Dp(spec.PillPadXDp), 0);

        if (_addressBox.LayoutParameters is LinearLayout.LayoutParams addrLp)
        {
            addrLp.Height = Dp(Math.Max(30, spec.IconDp + 2));
            _addressBox.LayoutParameters = addrLp;
        }

        _resizeHandle.SetTextSize(ComplexUnitType.Sp, Math.Max(14f, spec.IconTextSp + 1.5f));

        // Collapsed floating bubble size
        if (_bubbleView.LayoutParameters is FrameLayout.LayoutParams bubbleLp)
        {
            bubbleLp.Width = Dp(_bubbleSizeDp);
            bubbleLp.Height = Dp(_bubbleSizeDp);
            _bubbleView.LayoutParameters = bubbleLp;
        }
        if (_bubbleGloss.LayoutParameters is FrameLayout.LayoutParams glossLp)
        {
            glossLp.Height = Dp(Math.Max(14, _bubbleSizeDp / 2));
            _bubbleGloss.LayoutParameters = glossLp;
        }
        var (screenW, screenH) = GetScreenSize();
        _bubbleX = Math.Clamp(_bubbleX, Dp(4), Math.Max(Dp(4), screenW - Dp(_bubbleSizeDp + 4)));
        _bubbleY = Math.Clamp(_bubbleY, Dp(24), Math.Max(Dp(24), screenH - Dp(_bubbleSizeDp + 18)));
        if (_layoutParams != null && _windowManager != null && _viewAdded && !_isExpanded)
        {
            _layoutParams.Width = Dp(_bubbleSizeDp);
            _layoutParams.Height = Dp(_bubbleSizeDp);
            _layoutParams.X = _bubbleX;
            _layoutParams.Y = _bubbleY;
            try { _windowManager.UpdateViewLayout(_rootContainer, _layoutParams); }
            catch { /* ignore detached view */ }
        }

        RebuildBookmarkChips();
        UpdateSheetSizeButtons();

        if (showToast)
            ShowOverlayToast($"Button size: {spec.FullLabel} ({spec.IconDp}dp)");
    }

    private void ApplyIconButtonSize(Button button, int sizeDp, float textSp, int rightMarginDp)
    {
        if (button.LayoutParameters is LinearLayout.LayoutParams lp)
        {
            lp.Width = Dp(sizeDp);
            lp.Height = Dp(sizeDp);
            lp.RightMargin = Dp(rightMarginDp);
            button.LayoutParameters = lp;
        }
        button.SetTextSize(ComplexUnitType.Sp, textSp);
    }

    private void UpdateSheetSizeButtons()
    {
        for (var i = 0; i < _sheetSizeButtons.Length; i++)
        {
            var active = i == _buttonSizePreset;
            var btn = _sheetSizeButtons[i];
            btn.Background = active
                ? MakeVerticalGradientDrawable([TabActiveStart.ToArgb(), TabActiveEnd.ToArgb()], 99, Color.ParseColor("#8CFFFFFF"), 1)
                : MakeRoundedDrawable(GlassSurfaceSubtle, GlassBorderSoft, 99, 1);
            btn.SetTextColor(active ? TabActiveText : TextPrimary);
        }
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
            _overlayToastText.SetTextColor(Color.ParseColor("#FFE2E6"));
            _overlayToastText.Background = MakeRoundedDrawable(Color.ParseColor("#C7781C34"), Color.ParseColor("#A6FF8291"), 99, 1);
        }
        else
        {
            _overlayToastText.SetTextColor(Color.ParseColor("#D8FFEC"));
            _overlayToastText.Background = MakeRoundedDrawable(Color.ParseColor("#C7125C56"), Color.ParseColor("#9E91FFC8"), 99, 1);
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

    private Button MakeImportPillButton(string text, bool active)
    {
        var btn = new Button(this)
        {
            Text = text,
            TextSize = 10.5f,
            Background = active
                ? MakeGradientDrawable([ImportGradStart.ToArgb(), ImportGradEnd.ToArgb()], ImportBorder, 99, 1)
                : MakeRoundedDrawable(GlassSurface, GlassBorderSoft, 99, 1)
        };
        btn.SetAllCaps(false);
        btn.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        btn.SetTextColor(active ? TextPrimary : Color.ParseColor("#CCFFFFFF"));
        btn.SetPadding(Dp(10), 0, Dp(10), 0);
        btn.SetMinimumWidth(0);
        btn.SetMinimumHeight(0);
        return btn;
    }

    private Button MakeGlassIconButton(string text, Color fg, float textSp)
    {
        var btn = new Button(this)
        {
            Text = text,
            TextSize = textSp,
            Background = MakeLiquidGlassPillButtonDrawable()
        };
        btn.SetAllCaps(false);
        btn.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        btn.SetTextColor(fg);
        btn.SetPadding(0, 0, 0, 0);
        btn.SetMinimumWidth(0);
        btn.SetMinimumHeight(0);
        return btn;
    }

    private View MakeTrafficDot(Color color, int sizeDp, Action onClick, bool addRightMargin = true)
    {
        var baseCircle = MakeRoundedDrawable(color, Color.ParseColor("#4DFFFFFF"), 99, 0);
        var specular = new GradientDrawable(
            GradientDrawable.Orientation.TopBottom,
            [Color.ParseColor("#99FFFFFF").ToArgb(), Color.Transparent.ToArgb()]);
        specular.SetCornerRadius(Dp(99));

        var layers = new LayerDrawable([baseCircle, specular]);
        layers.SetLayerInset(1, Dp(2), Dp(1), Dp(2), Dp(Math.Max(3, sizeDp / 2)));

        var dot = new View(this)
        {
            Background = layers,
            Clickable = true
        };
        var lp = new LinearLayout.LayoutParams(Dp(sizeDp), Dp(sizeDp));
        if (addRightMargin) lp.RightMargin = Dp(Math.Max(4, sizeDp / 2));
        dot.LayoutParameters = lp;
        dot.Click += (_, _) => onClick();
        return dot;
    }

    private View MakeDivider()
    {
        var div = new View(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Dp(1)))
        };
        div.SetBackgroundColor(GlassDivider);
        return div;
    }

    private LinearLayout.LayoutParams MakeIconLp(int sizeDp, int rightMarginDp)
    {
        var lp = new LinearLayout.LayoutParams(Dp(sizeDp), Dp(sizeDp));
        lp.RightMargin = Dp(rightMarginDp);
        return lp;
    }

    private LayerDrawable MakeLiquidGlassWindowDrawable(int radiusDp)
    {
        var baseGlass = MakeGradientDrawable(
            [GlassGradStart.ToArgb(), GlassGradMid.ToArgb(), GlassGradEnd.ToArgb()],
            GlassBorder,
            radiusDp,
            1);

        var sheen = new GradientDrawable(
            GradientDrawable.Orientation.TopBottom,
            [GlassSheenTop.ToArgb(), GlassSheenMid.ToArgb(), Color.Transparent.ToArgb()]);
        sheen.SetCornerRadius(Dp(radiusDp));

        var layers = new LayerDrawable([baseGlass, sheen]);
        layers.SetLayerInset(1, Dp(1), Dp(1), Dp(1), Dp(1));
        return layers;
    }

    private LayerDrawable MakeLiquidGlassBubbleDrawable()
    {
        var outer = MakeRoundedDrawable(BubbleGlassBg, BubbleGlassBorder, 99, 2);
        var innerRim = new GradientDrawable(
            GradientDrawable.Orientation.TopBottom,
            [Color.ParseColor("#78FFFFFF").ToArgb(), Color.Transparent.ToArgb()]);
        innerRim.SetCornerRadius(Dp(99));

        var layers = new LayerDrawable([outer, innerRim]);
        layers.SetLayerInset(1, Dp(2), Dp(2), Dp(2), Dp(2));
        return layers;
    }

    private LayerDrawable MakeLiquidGlassPillButtonDrawable()
    {
        var baseFill = MakeRoundedDrawable(GlassSurface, GlassBorderSoft, 99, 1);
        var topHighlight = new GradientDrawable(
            GradientDrawable.Orientation.TopBottom,
            [Color.ParseColor("#48FFFFFF").ToArgb(), Color.Transparent.ToArgb()]);
        topHighlight.SetCornerRadius(Dp(99));

        var layers = new LayerDrawable([baseFill, topHighlight]);
        layers.SetLayerInset(1, Dp(1), Dp(1), Dp(1), Dp(1));
        return layers;
    }

    private GradientDrawable MakeGradientDrawable(int[] colors, Color stroke, int radiusDp, int strokeDp)
    {
        var d = new GradientDrawable(GradientDrawable.Orientation.TlBr, colors);
        d.SetCornerRadius(Dp(radiusDp));
        if (strokeDp > 0)
            d.SetStroke(Dp(strokeDp), stroke);
        return d;
    }

    private GradientDrawable MakeVerticalGradientDrawable(int[] colors, int radiusDp, Color? stroke = null, int strokeDp = 0)
    {
        var d = new GradientDrawable(GradientDrawable.Orientation.TopBottom, colors);
        d.SetCornerRadius(Dp(radiusDp));
        if (stroke.HasValue && strokeDp > 0)
            d.SetStroke(Dp(strokeDp), stroke.Value);
        return d;
    }

    private GradientDrawable MakeHorizontalGradientDrawable(int[] colors)
    {
        var d = new GradientDrawable(GradientDrawable.Orientation.LeftRight, colors);
        d.SetCornerRadius(Dp(99));
        return d;
    }

    private GradientDrawable MakeRoundedDrawable(Color fill, Color stroke, int radiusDp, int strokeDp)
    {
        var d = new GradientDrawable();
        d.SetColor(fill);
        d.SetCornerRadius(Dp(radiusDp));
        if (strokeDp > 0)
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
            owner.UpdateLockIcon(url);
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
                    var bDp = owner._bubbleSizeDp;
                    owner._bubbleX = Math.Clamp(_startX + (int)dx, owner.Dp(4), Math.Max(owner.Dp(4), sw - owner.Dp(bDp + 4)));
                    owner._bubbleY = Math.Clamp(_startY + (int)dy, owner.Dp(24), Math.Max(owner.Dp(24), sh - owner.Dp(bDp + 18)));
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
                        var snapDp = owner._bubbleSizeDp;
                        owner._bubbleX = (owner._bubbleX + owner.Dp(snapDp / 2)) < (screenW / 2)
                            ? owner.Dp(8)
                            : Math.Max(owner.Dp(8), screenW - owner.Dp(snapDp + 8));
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
