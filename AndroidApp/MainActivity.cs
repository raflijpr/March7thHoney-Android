using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Text;
using Android.Util;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using March7thHoney.AndroidApp.Services;
using March7thHoney.ServerHost;

namespace March7thHoney.AndroidApp;

[Activity(
    Label = "March7thHoney",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden)]
public sealed class MainActivity : Activity
{
    private const int RequestImportResource = 7001;
    private const int RequestPostNotifications = 7002;
    private const int RequestOverlayPermission = 7003;
    private const int RequestImportConfig = 7004;
    private const int RequestExportConfig = 7005;
    private const int RequestImportIntoFolder = 7006;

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

    private string? _workDir;
    private bool _autoScroll = true;
    private bool _importingResource;
    private bool _importingConfig;
    private int _activeTab;
    private string _currentWebPath = "/player/index.html";
    private string? _pendingFloatingUrl;
    private string? _pendingImportFolder;
    private Action? _onFolderImported;

    // Header
    private TextView _statusBadge = null!;

    // Tab containers & nav buttons
    private View _serverView = null!;
    private View _consoleView = null!;
    private View _webViewContainer = null!;
    private Button[] _tabButtons = null!;

    // Server tab controls
    private TextView _dispatchInfoText = null!;
    private TextView _gatewayInfoText = null!;
    private TextView _resourceStatusText = null!;
    private TextView _configStatusText = null!;
    private TextView _configPathText = null!;
    private TextView _adminKeyText = null!;
    private TextView _errorBannerText = null!;
    private Button _startStopButton = null!;
    private Button _importResourceButton = null!;
    private Button _downloadResourceButton = null!;
    private Button _importConfigButton = null!;
    private EditText _resourceUrlInput = null!;
    private Switch _lanSwitch = null!;
    private TextView _overlayPermStatusText = null!;
    private EditText _floatingUrlInput = null!;
    private Button _floatingToggleButton = null!;
    private TextView _floatingButtonSizeLabel = null!;
    private Button[] _floatingSizeButtons = null!;

    // Console tab controls
    private ScrollView _logScrollView = null!;
    private TextView _logTextView = null!;
    private EditText _commandInput = null!;
    private CheckBox _autoScrollCheck = null!;

    // Web tab controls
    private Android.Webkit.WebView _webView = null!;
    private TextView _webHintText = null!;
    private Button _playerTabBtn = null!;
    private Button _adminTabBtn = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
        {
#pragma warning disable CA1422
            Window?.SetStatusBarColor(BgColor);
            Window?.SetNavigationBarColor(SurfaceColor);
#pragma warning restore CA1422
        }

        BuildUi();
        RequestNotificationPermissionIfNeeded();
        _ = InitializeWorkspaceAsync();
    }

    protected override void OnStart()
    {
        base.OnStart();
        ServerForegroundService.OnStateChanged += HandleStateChanged;
        ServerForegroundService.OnLogAdded += HandleLogAdded;
        ServerForegroundService.OnResourceStatusChanged += HandleResourceStatusChanged;
        FloatingBrowserService.OnRunningChanged += HandleFloatingRunningChanged;
        RefreshLogView();
        UpdateUiForState(ServerForegroundService.CurrentState);
        RefreshFloatingBrowserCard();
    }

    protected override void OnStop()
    {
        ServerForegroundService.OnStateChanged -= HandleStateChanged;
        ServerForegroundService.OnLogAdded -= HandleLogAdded;
        ServerForegroundService.OnResourceStatusChanged -= HandleResourceStatusChanged;
        FloatingBrowserService.OnRunningChanged -= HandleFloatingRunningChanged;
        base.OnStop();
    }

    private async Task InitializeWorkspaceAsync()
    {
        try
        {
            _workDir = await AssetBootstrapper.EnsureConfigExtractedAsync(this);
            try
            {
                await AssetBootstrapper.TryAutoDetectLocalResourceBinAsync(this, _workDir);
            }
            catch
            {
                // Non-fatal; user can still supply URL or pick Resource.bin manually.
            }
            RunOnUiThread(() =>
            {
                RefreshServerMeta();
                UpdateUiForState(ServerForegroundService.CurrentState);
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                _errorBannerText.Text = $"Workspace init error: {ex.Message}";
                _errorBannerText.Visibility = ViewStates.Visible;
            });
        }
    }

    private void RequestNotificationPermissionIfNeeded()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        if (CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
            RequestPermissions([Manifest.Permission.PostNotifications], RequestPostNotifications);
    }

    private void BuildUi()
    {
        var root = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };
        root.SetBackgroundColor(BgColor);
        root.SetFitsSystemWindows(true);

        // Header bar
        var header = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        header.SetBackgroundColor(SurfaceColor);
        header.SetPadding(Dp(16), Dp(14), Dp(16), Dp(14));
        header.SetGravity(GravityFlags.CenterVertical);

        var titleStack = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        };
        var title = new TextView(this)
        {
            Text = "March7thHoney",
            TextSize = 18f
        };
        title.SetTextColor(TextPrimary);
        title.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);

        var subtitle = new TextView(this)
        {
            Text = "Localhost Server · UID 10001 (GM)",
            TextSize = 12f
        };
        subtitle.SetTextColor(TextSecondary);
        titleStack.AddView(title);
        titleStack.AddView(subtitle);

        _statusBadge = new TextView(this)
        {
            Text = "STOPPED",
            TextSize = 11f
        };
        _statusBadge.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _statusBadge.SetPadding(Dp(10), Dp(5), Dp(10), Dp(5));
        _statusBadge.Background = MakeRoundedDrawable(SurfaceAltColor, BorderColor, 99);
        _statusBadge.SetTextColor(TextSecondary);

        header.AddView(titleStack);
        header.AddView(_statusBadge);
        root.AddView(header);

        // Content container
        var contentHost = new FrameLayout(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f)
        };

        _serverView = BuildServerTab();
        _consoleView = BuildConsoleTab();
        _webViewContainer = BuildWebPanelTab();

        contentHost.AddView(_serverView);
        contentHost.AddView(_consoleView);
        contentHost.AddView(_webViewContainer);
        root.AddView(contentHost);

        // Bottom tab bar
        var tabBar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        tabBar.SetBackgroundColor(SurfaceColor);
        tabBar.SetPadding(Dp(8), Dp(8), Dp(8), Dp(8));

        _tabButtons =
        [
            CreateTabButton("Server", 0),
            CreateTabButton("Console", 1),
            CreateTabButton("Web Panel", 2)
        ];
        foreach (var btn in _tabButtons)
            tabBar.AddView(btn);

        root.AddView(tabBar);
        SetContentView(root);
        SwitchTab(0);
    }

    private View BuildServerTab()
    {
        var scroll = new ScrollView(this)
        {
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };
        var body = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        body.SetPadding(Dp(16), Dp(16), Dp(16), Dp(24));

        // Error banner
        _errorBannerText = new TextView(this)
        {
            Visibility = ViewStates.Gone,
            TextSize = 13f
        };
        _errorBannerText.SetTextColor(Color.White);
        _errorBannerText.SetPadding(Dp(14), Dp(12), Dp(14), Dp(12));
        _errorBannerText.Background = MakeRoundedDrawable(Color.ParseColor("#4A1E2B"), AccentPink, 12);
        var errLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        errLp.BottomMargin = Dp(12);
        body.AddView(_errorBannerText, errLp);

        // Start/Stop button
        _startStopButton = MakeActionButton("Start Server", AccentCyan, Color.ParseColor("#081018"));
        _startStopButton.Click += (_, _) => OnStartStopClicked();
        var btnLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(52));
        btnLp.BottomMargin = Dp(14);
        body.AddView(_startStopButton, btnLp);

        // Connection card
        var connCard = CreateCard("Endpoints & Localhost Auth");
        _dispatchInfoText = AddCardInfoRow(connCard, "Dispatch HTTP", "http://127.0.0.1:21000");
        _gatewayInfoText = AddCardInfoRow(connCard, "Game KCP UDP", "127.0.0.1:23301");
        AddCardInfoRow(connCard, "Auto-Login", "Any login -> UID 10001 (GM / Developer)");

        var adminRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        adminRow.SetGravity(GravityFlags.CenterVertical);
        adminRow.SetPadding(0, Dp(6), 0, 0);

        var adminCol = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        };
        var adminLabel = new TextView(this) { Text = "Admin Key (/admin)", TextSize = 11f };
        adminLabel.SetTextColor(TextSecondary);
        _adminKeyText = new TextView(this) { Text = "...", TextSize = 12f };
        _adminKeyText.SetTextColor(TextPrimary);
        _adminKeyText.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        adminCol.AddView(adminLabel);
        adminCol.AddView(_adminKeyText);

        var copyKeyBtn = MakeSmallButton("Copy");
        copyKeyBtn.Click += (_, _) => CopyToClipboard("AdminKey", _adminKeyText.Text ?? "");
        adminRow.AddView(adminCol);
        adminRow.AddView(copyKeyBtn);
        connCard.AddView(adminRow);
        body.AddView(connCard);

        // Network card
        var netCard = CreateCard("Network Binding");
        var lanRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        lanRow.SetGravity(GravityFlags.CenterVertical);
        var lanTextCol = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        };
        var lanTitle = new TextView(this) { Text = "Allow LAN Connections (0.0.0.0)", TextSize = 14f };
        lanTitle.SetTextColor(TextPrimary);
        var lanSub = new TextView(this) { Text = "Off = Localhost only (127.0.0.1). Restart server after changing.", TextSize = 12f };
        lanSub.SetTextColor(TextSecondary);
        lanTextCol.AddView(lanTitle);
        lanTextCol.AddView(lanSub);

        _lanSwitch = new Switch(this);
        _lanSwitch.CheckedChange += (_, e) => OnLanSwitchChanged(e.IsChecked);
        lanRow.AddView(lanTextCol);
        lanRow.AddView(_lanSwitch);
        netCard.AddView(lanRow);
        body.AddView(netCard);

        // Resource.bin card
        var resCard = CreateCard("Game Data (Resource.bin)");
        _resourceStatusText = new TextView(this) { Text = "Checking...", TextSize = 13f };
        _resourceStatusText.SetTextColor(TextSecondary);
        var resTextLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        resTextLp.BottomMargin = Dp(10);
        resCard.AddView(_resourceStatusText, resTextLp);

        _resourceUrlInput = new EditText(this)
        {
            Hint = "Auto-download URL (optional, saves to Config.json)",
            TextSize = 12.5f
        };
        _resourceUrlInput.SetSingleLine(true);
        _resourceUrlInput.SetTextColor(TextPrimary);
        _resourceUrlInput.SetHintTextColor(TextSecondary);
        _resourceUrlInput.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));
        _resourceUrlInput.Background = MakeRoundedDrawable(BgColor, BorderColor, 10);
        var urlLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        urlLp.BottomMargin = Dp(10);
        resCard.AddView(_resourceUrlInput, urlLp);

        var resBtnRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };

        _downloadResourceButton = MakeActionButton("Auto-Download", AccentCyan, Color.ParseColor("#081018"));
        _downloadResourceButton.Click += (_, _) => _ = DownloadResourceFromUrlAsync();
        var dlLp = new LinearLayout.LayoutParams(0, Dp(44), 1f);
        dlLp.RightMargin = Dp(8);
        resBtnRow.AddView(_downloadResourceButton, dlLp);

        _importResourceButton = MakeActionButton("Import File", SurfaceAltColor, TextPrimary, BorderColor);
        _importResourceButton.Click += (_, _) => LaunchResourcePicker();
        resBtnRow.AddView(_importResourceButton, new LinearLayout.LayoutParams(0, Dp(44), 1f));
        resCard.AddView(resBtnRow);
        body.AddView(resCard);

        // Config folder card
        var cfgCard = CreateCard("Config Folder");
        _configStatusText = new TextView(this) { Text = "Checking...", TextSize = 13f };
        _configStatusText.SetTextColor(TextSecondary);
        var cfgStatusLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        cfgStatusLp.BottomMargin = Dp(4);
        cfgCard.AddView(_configStatusText, cfgStatusLp);

        _configPathText = new TextView(this) { Text = "March7thHoney/Config", TextSize = 11f };
        _configPathText.SetTextColor(TextSecondary);
        _configPathText.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        var cfgPathLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        cfgPathLp.BottomMargin = Dp(10);
        cfgCard.AddView(_configPathText, cfgPathLp);

        var cfgPrimaryRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        var openFolderBtn = MakeActionButton("Open Folder", AccentCyan, Color.ParseColor("#081018"));
        openFolderBtn.Click += (_, _) => _ = OpenConfigFolderBrowserAsync();
        var openFolderLp = new LinearLayout.LayoutParams(0, Dp(44), 1f) { RightMargin = Dp(8) };
        cfgPrimaryRow.AddView(openFolderBtn, openFolderLp);

        _importConfigButton = MakeActionButton("Import File", SurfaceAltColor, TextPrimary, BorderColor);
        _importConfigButton.Click += (_, _) => LaunchFolderImportPicker(null);
        cfgPrimaryRow.AddView(_importConfigButton, new LinearLayout.LayoutParams(0, Dp(44), 1f));
        var cfgPrimaryLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        cfgPrimaryLp.BottomMargin = Dp(8);
        cfgCard.AddView(cfgPrimaryRow, cfgPrimaryLp);

        var cfgQuickRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        var configJsonBtn = MakeSmallButton("Config.json");
        configJsonBtn.Click += (_, _) => _ = OpenConfigEditorAsync();
        var filesAppBtn = MakeSmallButton("Files App");
        filesAppBtn.Click += (_, _) => OpenConfigFolderExternal();
        var copyCfgPathBtn = MakeSmallButton("Copy Path");
        copyCfgPathBtn.Click += (_, _) => CopyConfigFolderPath();

        cfgQuickRow.AddView(configJsonBtn, new LinearLayout.LayoutParams(0, Dp(36), 1f) { RightMargin = Dp(6) });
        cfgQuickRow.AddView(filesAppBtn, new LinearLayout.LayoutParams(0, Dp(36), 1f) { RightMargin = Dp(6) });
        cfgQuickRow.AddView(copyCfgPathBtn, new LinearLayout.LayoutParams(0, Dp(36), 1f));
        cfgCard.AddView(cfgQuickRow);
        body.AddView(cfgCard);

        // Floating browser overlay card
        var floatingCard = CreateCard("Floating Browser Overlay");
        _overlayPermStatusText = new TextView(this)
        {
            Text = "Checking overlay permission...",
            TextSize = 12.5f
        };
        _overlayPermStatusText.SetTextColor(TextSecondary);
        var overlayStatusLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        overlayStatusLp.BottomMargin = Dp(8);
        floatingCard.AddView(_overlayPermStatusText, overlayStatusLp);

        var floatingDesc = new TextView(this)
        {
            Text = "Open SRTools (srtools.punklorde.org), local panels, or any website in a floating window over your game with built-in file import/export.",
            TextSize = 12f
        };
        floatingDesc.SetTextColor(TextSecondary);
        var floatingDescLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        floatingDescLp.BottomMargin = Dp(10);
        floatingCard.AddView(floatingDesc, floatingDescLp);

        _floatingUrlInput = new EditText(this)
        {
            Text = FloatingBrowserBookmarks.DefaultUrl,
            Hint = "https://srtools.punklorde.org or any URL",
            TextSize = 12.5f,
            InputType = InputTypes.ClassText | InputTypes.TextVariationUri
        };
        _floatingUrlInput.SetSingleLine(true);
        _floatingUrlInput.SetTextColor(TextPrimary);
        _floatingUrlInput.SetHintTextColor(TextSecondary);
        _floatingUrlInput.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));
        _floatingUrlInput.Background = MakeRoundedDrawable(BgColor, BorderColor, 10);
        var fUrlLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        fUrlLp.BottomMargin = Dp(10);
        floatingCard.AddView(_floatingUrlInput, fUrlLp);

        _floatingToggleButton = MakeActionButton("Launch Floating Browser", AccentCyan, Color.ParseColor("#081018"));
        _floatingToggleButton.Click += (_, _) => OnFloatingToggleClicked();
        var fBtnLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(46));
        fBtnLp.BottomMargin = Dp(8);
        floatingCard.AddView(_floatingToggleButton, fBtnLp);

        var quickRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        var srToolsBtn = MakeSmallButton("SRTools");
        srToolsBtn.Click += (_, _) => OpenFloatingBrowserAt(FloatingBrowserBookmarks.DefaultUrl);
        var playerFloatBtn = MakeSmallButton("Player");
        playerFloatBtn.Click += (_, _) => OpenFloatingBrowserAt($"{GetLoopbackWebBase()}/player/index.html");
        var adminFloatBtn = MakeSmallButton("Admin");
        adminFloatBtn.Click += (_, _) => OpenFloatingBrowserAt($"{GetLoopbackWebBase()}/admin/index.html");

        var qLp1 = new LinearLayout.LayoutParams(0, Dp(36), 1f) { RightMargin = Dp(6) };
        var qLp2 = new LinearLayout.LayoutParams(0, Dp(36), 1f) { RightMargin = Dp(6) };
        var qLp3 = new LinearLayout.LayoutParams(0, Dp(36), 1f);
        quickRow.AddView(srToolsBtn, qLp1);
        quickRow.AddView(playerFloatBtn, qLp2);
        quickRow.AddView(adminFloatBtn, qLp3);
        floatingCard.AddView(quickRow);

        // Button size setting row
        var btnSizeRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        var btnSizeRowLp = (LinearLayout.LayoutParams)btnSizeRow.LayoutParameters!;
        btnSizeRowLp.TopMargin = Dp(10);
        btnSizeRow.SetGravity(GravityFlags.CenterVertical);

        _floatingButtonSizeLabel = new TextView(this)
        {
            Text = "Button Size",
            TextSize = 12f
        };
        _floatingButtonSizeLabel.SetTextColor(TextSecondary);
        btnSizeRow.AddView(_floatingButtonSizeLabel, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        var sizeShortLabels = new[] { "S", "M", "L", "XL" };
        _floatingSizeButtons = new Button[sizeShortLabels.Length];
        for (var i = 0; i < sizeShortLabels.Length; i++)
        {
            var presetIndex = i;
            var sizeBtn = MakeSmallButton(sizeShortLabels[i]);
            sizeBtn.SetPadding(0, 0, 0, 0);
            sizeBtn.SetMinimumWidth(0);
            sizeBtn.SetMinimumHeight(0);
            sizeBtn.Click += (_, _) => OnFloatingButtonSizeClicked(presetIndex);
            _floatingSizeButtons[i] = sizeBtn;
            var sLp = new LinearLayout.LayoutParams(Dp(40), Dp(34));
            if (i < sizeShortLabels.Length - 1) sLp.RightMargin = Dp(5);
            btnSizeRow.AddView(sizeBtn, sLp);
        }
        floatingCard.AddView(btnSizeRow);
        body.AddView(floatingCard);

        // Client guide card
        var guideCard = CreateCard("How to Connect");
        var guideText = new TextView(this)
        {
            Text = "1. Set Resource.bin URL, place Resource.bin in Downloads, or tap Import File.\n" +
                   "2. Tap Start Server (auto-fetches Resource.bin if missing).\n" +
                   "3. Point your HSR Android client proxy/patch to 127.0.0.1:21000.\n" +
                   "4. Type any username & password in-game — auto-logs into UID 10001 (GM).",
            TextSize = 12.5f
        };
        guideText.SetTextColor(TextSecondary);
        guideText.SetLineSpacing(Dp(3), 1f);
        guideCard.AddView(guideText);
        body.AddView(guideCard);

        scroll.AddView(body);
        return scroll;
    }

    private View BuildConsoleTab()
    {
        var layout = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };
        layout.SetPadding(Dp(12), Dp(12), Dp(12), Dp(12));

        // Toolbar
        var bar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        bar.SetGravity(GravityFlags.CenterVertical);

        _autoScrollCheck = new CheckBox(this) { Text = "Auto-scroll", Checked = true };
        _autoScrollCheck.SetTextColor(TextSecondary);
        _autoScrollCheck.CheckedChange += (_, e) => _autoScroll = e.IsChecked;
        bar.AddView(_autoScrollCheck, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        var clearBtn = MakeSmallButton("Clear");
        clearBtn.Click += (_, _) =>
        {
            ServerForegroundService.ClearLogs();
            _logTextView.Text = string.Empty;
        };
        bar.AddView(clearBtn);
        layout.AddView(bar);

        // Log output
        _logScrollView = new ScrollView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f)
        };
        _logScrollView.Background = MakeRoundedDrawable(Color.ParseColor("#0A0C12"), BorderColor, 10);
        _logScrollView.SetPadding(Dp(10), Dp(10), Dp(10), Dp(10));

        _logTextView = new TextView(this)
        {
            TextSize = 11f,
            Text = ""
        };
        _logTextView.SetTextColor(Color.ParseColor("#D4DCEB"));
        _logTextView.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        _logTextView.SetTextIsSelectable(true);
        _logScrollView.AddView(_logTextView);
        var logLp = (LinearLayout.LayoutParams)_logScrollView.LayoutParameters!;
        logLp.TopMargin = Dp(8);
        logLp.BottomMargin = Dp(8);
        layout.AddView(_logScrollView);

        // Quick command chips
        var chipScroll = new HorizontalScrollView(this)
        {
            HorizontalScrollBarEnabled = false,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        var chipRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        foreach (var cmd in new[] { "help", "scene reload", "giveall", "unstuck" })
        {
            var cBtn = MakeSmallButton(cmd);
            var chipLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
            chipLp.RightMargin = Dp(6);
            cBtn.Click += (_, _) =>
            {
                _commandInput.Text = cmd;
                _commandInput.SetSelection(cmd.Length);
            };
            chipRow.AddView(cBtn, chipLp);
        }
        chipScroll.AddView(chipRow);
        var chipScrollLp = (LinearLayout.LayoutParams)chipScroll.LayoutParameters!;
        chipScrollLp.BottomMargin = Dp(8);
        layout.AddView(chipScroll);

        // Input row
        var inputRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        inputRow.SetGravity(GravityFlags.CenterVertical);

        _commandInput = new EditText(this)
        {
            Hint = "Command (e.g. give 101 10 or scene reload)",
            TextSize = 13f
        };
        _commandInput.SetSingleLine(true);
        _commandInput.SetTextColor(TextPrimary);
        _commandInput.SetHintTextColor(TextSecondary);
        _commandInput.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));
        _commandInput.Background = MakeRoundedDrawable(SurfaceColor, BorderColor, 10);
        _commandInput.ImeOptions = Android.Views.InputMethods.ImeAction.Send;
        _commandInput.EditorAction += (_, e) =>
        {
            if (e.ActionId == Android.Views.InputMethods.ImeAction.Send)
                SendConsoleCommand();
        };
        var inputLp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        inputLp.RightMargin = Dp(8);
        inputRow.AddView(_commandInput, inputLp);

        var sendBtn = MakeActionButton("Send", AccentCyan, Color.ParseColor("#081018"));
        sendBtn.Click += (_, _) => SendConsoleCommand();
        inputRow.AddView(sendBtn, new LinearLayout.LayoutParams(Dp(78), Dp(42)));

        layout.AddView(inputRow);
        return layout;
    }

    private View BuildWebPanelTab()
    {
        var layout = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };

        var bar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        bar.SetBackgroundColor(SurfaceAltColor);
        bar.SetPadding(Dp(10), Dp(8), Dp(10), Dp(8));

        _playerTabBtn = MakeSmallButton("Player Console");
        _adminTabBtn = MakeSmallButton("Admin Panel");
        var reloadBtn = MakeSmallButton("Reload");
        var browserBtn = MakeSmallButton("Browser");
        var floatBtn = MakeSmallButton("Float");

        _playerTabBtn.Click += (_, _) => LoadWebPath("/player/index.html");
        _adminTabBtn.Click += (_, _) => LoadWebPath("/admin/index.html");
        reloadBtn.Click += (_, _) => LoadWebPath(_currentWebPath);
        browserBtn.Click += (_, _) => OpenCurrentWebInBrowser();
        floatBtn.Click += (_, _) => OpenFloatingBrowserAt(
            ServerForegroundService.CurrentState == ServerRuntimeState.Running
                ? $"{GetLoopbackWebBase()}{_currentWebPath}"
                : FloatingBrowserBookmarks.DefaultUrl);

        var spacing = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        spacing.RightMargin = Dp(6);
        bar.AddView(_playerTabBtn, spacing);
        bar.AddView(_adminTabBtn, spacing);
        bar.AddView(reloadBtn, spacing);
        bar.AddView(browserBtn, spacing);
        bar.AddView(floatBtn);
        layout.AddView(bar);

        _webHintText = new TextView(this)
        {
            Text = "Start the server on the Server tab to open Player Console or Admin Panel.",
            TextSize = 13f,
            Gravity = GravityFlags.Center
        };
        _webHintText.SetTextColor(TextSecondary);
        _webHintText.SetPadding(Dp(20), Dp(24), Dp(20), Dp(24));
        layout.AddView(_webHintText, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        _webView = new Android.Webkit.WebView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f),
            Visibility = ViewStates.Gone
        };
        _webView.Settings.JavaScriptEnabled = true;
        _webView.Settings.DomStorageEnabled = true;
        _webView.Settings.BuiltInZoomControls = true;
        _webView.Settings.DisplayZoomControls = false;
        _webView.Settings.MixedContentMode = MixedContentHandling.AlwaysAllow;
        _webView.SetWebViewClient(new LocalWebViewClient());
        layout.AddView(_webView);

        return layout;
    }

    private void OnStartStopClicked()
    {
        var state = ServerForegroundService.CurrentState;
        if (state is ServerRuntimeState.Starting or ServerRuntimeState.Stopping) return;

        if (state != ServerRuntimeState.Running && !string.IsNullOrEmpty(_workDir))
        {
            try { AssetBootstrapper.SetResourceDownloadUrl(_workDir, _resourceUrlInput.Text ?? string.Empty); }
            catch { /* non-fatal */ }
        }

        var intent = new Intent(this, typeof(ServerForegroundService));
        if (state == ServerRuntimeState.Running)
        {
            intent.SetAction(ServerForegroundService.ActionStop);
            StartService(intent);
        }
        else
        {
            intent.SetAction(ServerForegroundService.ActionStart);
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                StartForegroundService(intent);
            else
                StartService(intent);
        }
    }

    private void OnLanSwitchChanged(bool isChecked)
    {
        if (string.IsNullOrEmpty(_workDir)) return;
        try
        {
            AssetBootstrapper.SetBindLanEnabled(_workDir, isChecked);
            if (ServerForegroundService.CurrentState == ServerRuntimeState.Running)
                Toast.MakeText(this, "Saved. Restart server to apply bind address.", ToastLength.Short)?.Show();
        }
        catch (Exception ex)
        {
            Toast.MakeText(this, $"Failed to update Config.json: {ex.Message}", ToastLength.Long)?.Show();
        }
    }

    private void LaunchResourcePicker()
    {
        if (_importingResource) return;
        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("*/*");
        StartActivityForResult(intent, RequestImportResource);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == RequestImportResource && resultCode == Result.Ok && data?.Data != null)
            _ = ImportSelectedResourceAsync(data.Data);
        else if (requestCode == RequestImportConfig && resultCode == Result.Ok && data?.Data != null)
            _ = ImportSelectedConfigAsync(data.Data);
        else if (requestCode == RequestExportConfig && resultCode == Result.Ok && data?.Data != null)
            _ = ExportSelectedConfigAsync(data.Data);
        else if (requestCode == RequestImportIntoFolder && resultCode == Result.Ok && data?.Data != null)
            _ = ImportSelectedFileToFolderAsync(data.Data, _pendingImportFolder);
        else if (requestCode == RequestOverlayPermission)
        {
            RefreshFloatingBrowserCard();
            var pending = _pendingFloatingUrl;
            _pendingFloatingUrl = null;
            if (!string.IsNullOrWhiteSpace(pending) && HasOverlayPermission())
                StartFloatingBrowserService(pending);
        }
    }

    private void LaunchFolderImportPicker(string? targetFolder)
    {
        if (_importingConfig) return;
        _pendingImportFolder = targetFolder;
        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        // Leave MIME type open because OEM file managers misclassify .json, .lua, and .bin files.
        intent.SetType("*/*");
        intent.AddFlags(ActivityFlags.GrantReadUriPermission);
        StartActivityForResult(intent, RequestImportIntoFolder);
    }

    private void LaunchConfigExportPicker()
    {
        var intent = new Intent(Intent.ActionCreateDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("application/json");
        intent.PutExtra(Intent.ExtraTitle, "Config.json");
        StartActivityForResult(intent, RequestExportConfig);
    }

    private void CopyConfigFolderPath()
    {
        if (string.IsNullOrEmpty(_workDir))
        {
            Toast.MakeText(this, "Workspace is still initializing.", ToastLength.Short)?.Show();
            return;
        }
        CopyToClipboard("Config folder path", AssetBootstrapper.GetConfigDirectory(_workDir));
    }

    private void OpenConfigFolderExternal(string? folderPath = null)
    {
        if (string.IsNullOrEmpty(_workDir))
        {
            Toast.MakeText(this, "Workspace is still initializing.", ToastLength.Short)?.Show();
            return;
        }

        var targetDir = string.IsNullOrWhiteSpace(folderPath)
            ? AssetBootstrapper.GetConfigDirectory(_workDir)
            : folderPath;
        Directory.CreateDirectory(targetDir);

        var rel = System.IO.Path.GetRelativePath(_workDir, targetDir).Replace('\\', '/');
        var subPath = rel == "." ? string.Empty : $"/{rel.Trim('/')}";

        try
        {
            var docId = $"primary:Android/data/{PackageName}/files/March7thHoney{subPath}";
            var folderUri = Android.Provider.DocumentsContract.BuildDocumentUri("com.android.externalstorage.documents", docId);
            if (folderUri != null)
            {
                var intent = new Intent(Intent.ActionView);
                intent.SetDataAndType(folderUri, "vnd.android.document/directory");
                intent.AddFlags(ActivityFlags.GrantReadUriPermission);
                StartActivity(intent);
                return;
            }
        }
        catch
        {
            // Android 11+ scoped storage blocks direct external browsing of Android/data on many devices.
        }

        CopyToClipboard("Config folder path", targetDir);
        Toast.MakeText(this, "Cannot open Android/data directly on this device. Folder path copied.", ToastLength.Long)?.Show();
    }

    private async Task OpenConfigFolderBrowserAsync()
    {
        try
        {
            if (string.IsNullOrEmpty(_workDir))
                _workDir = await AssetBootstrapper.EnsureConfigExtractedAsync(this);

            var configDir = AssetBootstrapper.GetConfigDirectory(_workDir);
            Directory.CreateDirectory(configDir);
            RunOnUiThread(() => ShowConfigFolderDialog(_workDir, configDir));
        }
        catch (Exception ex)
        {
            RunOnUiThread(() => Toast.MakeText(this, $"Failed to open Config folder: {ex.Message}", ToastLength.Long)?.Show());
        }
    }

    private void ShowConfigFolderDialog(string rootDir, string initialFolder)
    {
        var currentFolder = initialFolder;

        var container = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        container.SetBackgroundColor(SurfaceColor);
        container.SetPadding(Dp(16), Dp(14), Dp(16), Dp(14));

        var heading = new TextView(this)
        {
            Text = "Config Folder",
            TextSize = 16f
        };
        heading.SetTextColor(AccentCyan);
        heading.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        container.AddView(heading);

        var pathLabel = new TextView(this) { TextSize = 11f };
        pathLabel.SetTextColor(TextSecondary);
        pathLabel.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        var pathLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        pathLp.TopMargin = Dp(2);
        pathLp.BottomMargin = Dp(10);
        container.AddView(pathLabel, pathLp);

        var actionRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        var upBtn = MakeSmallButton("Up");
        var importHereBtn = MakeSmallButton("Import Here");
        var filesBtn = MakeSmallButton("Files App");
        actionRow.AddView(upBtn, new LinearLayout.LayoutParams(0, Dp(36), 0.8f) { RightMargin = Dp(6) });
        actionRow.AddView(importHereBtn, new LinearLayout.LayoutParams(0, Dp(36), 1.2f) { RightMargin = Dp(6) });
        actionRow.AddView(filesBtn, new LinearLayout.LayoutParams(0, Dp(36), 1f));
        var actionLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        actionLp.BottomMargin = Dp(8);
        container.AddView(actionRow, actionLp);

        var listScroll = new ScrollView(this);
        listScroll.Background = MakeRoundedDrawable(BgColor, BorderColor, 10);
        listScroll.SetPadding(Dp(8), Dp(8), Dp(8), Dp(8));

        var listLayout = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        listScroll.AddView(listLayout);
        var scrollLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(320));
        scrollLp.BottomMargin = Dp(10);
        container.AddView(listScroll, scrollLp);

        var footerRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        var copyBtn = MakeSmallButton("Copy Path");
        var closeBtn = MakeActionButton("Close", SurfaceAltColor, TextPrimary, BorderColor);
        footerRow.AddView(copyBtn, new LinearLayout.LayoutParams(0, Dp(40), 1f) { RightMargin = Dp(8) });
        footerRow.AddView(closeBtn, new LinearLayout.LayoutParams(0, Dp(40), 1f));
        container.AddView(footerRow);

        void RenderFolder()
        {
            pathLabel.Text = currentFolder;
            var atRoot = string.Equals(
                System.IO.Path.GetFullPath(currentFolder).TrimEnd(System.IO.Path.DirectorySeparatorChar),
                System.IO.Path.GetFullPath(rootDir).TrimEnd(System.IO.Path.DirectorySeparatorChar),
                StringComparison.Ordinal);
            upBtn.Enabled = !atRoot;
            listLayout.RemoveAllViews();

            string[] dirs;
            string[] files;
            try
            {
                dirs = Directory.GetDirectories(currentFolder).OrderBy(System.IO.Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToArray();
                files = Directory.GetFiles(currentFolder).OrderBy(System.IO.Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch (Exception ex)
            {
                var errView = new TextView(this) { Text = $"Error reading folder: {ex.Message}", TextSize = 12f };
                errView.SetTextColor(AccentPink);
                errView.SetPadding(Dp(8), Dp(8), Dp(8), Dp(8));
                listLayout.AddView(errView);
                return;
            }

            if (dirs.Length == 0 && files.Length == 0)
            {
                var emptyView = new TextView(this) { Text = "Folder is empty.", TextSize = 12f };
                emptyView.SetTextColor(TextSecondary);
                emptyView.SetPadding(Dp(8), Dp(12), Dp(8), Dp(12));
                listLayout.AddView(emptyView);
                return;
            }

            foreach (var dir in dirs)
            {
                var name = System.IO.Path.GetFileName(dir);
                var row = BuildFolderEntryRow($"[DIR]  {name}", "Open", AccentCyan, () =>
                {
                    currentFolder = dir;
                    RenderFolder();
                });
                listLayout.AddView(row);
            }

            foreach (var file in files)
            {
                var name = System.IO.Path.GetFileName(file);
                long size = 0;
                try { size = new FileInfo(file).Length; }
                catch { /* ignore */ }
                var sizeLabel = FormatFileSize(size);
                var row = BuildFolderEntryRow(name, sizeLabel, TextPrimary, () =>
                {
                    if (AssetBootstrapper.IsEditableTextFile(file))
                    {
                        _ = OpenTextFileEditorAsync(file);
                    }
                    else
                    {
                        CopyToClipboard("File path", file);
                        Toast.MakeText(this, "Binary file path copied (edit externally).", ToastLength.Short)?.Show();
                    }
                });
                listLayout.AddView(row);
            }
        }

        var dialogBuilder = new AlertDialog.Builder(this);
        dialogBuilder.SetView(container);
        var dialog = dialogBuilder.Create();

        upBtn.Click += (_, _) =>
        {
            var parent = System.IO.Path.GetDirectoryName(currentFolder);
            if (!string.IsNullOrEmpty(parent) && AssetBootstrapper.IsPathInsideDirectory(rootDir, parent))
            {
                currentFolder = parent;
                RenderFolder();
            }
        };
        importHereBtn.Click += (_, _) =>
        {
            _onFolderImported = () => RunOnUiThread(RenderFolder);
            LaunchFolderImportPicker(currentFolder);
        };
        filesBtn.Click += (_, _) => OpenConfigFolderExternal(currentFolder);
        copyBtn.Click += (_, _) => CopyToClipboard("Folder path", currentFolder);
        closeBtn.Click += (_, _) =>
        {
            _onFolderImported = null;
            dialog?.Dismiss();
        };

        if (dialog != null)
            dialog.DismissEvent += (_, _) => _onFolderImported = null;
        RenderFolder();
        dialog?.Show();
    }

    private LinearLayout BuildFolderEntryRow(string label, string meta, Color textColor, Action onClick)
    {
        var row = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        ((LinearLayout.LayoutParams)row.LayoutParameters!).BottomMargin = Dp(6);
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(Dp(10), Dp(9), Dp(10), Dp(9));
        row.Background = MakeRoundedDrawable(SurfaceAltColor, BorderColor, 8);
        row.Clickable = true;
        row.Click += (_, _) => onClick();

        var nameView = new TextView(this) { Text = label, TextSize = 12f };
        nameView.SetTextColor(textColor);
        nameView.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        row.AddView(nameView, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f) { RightMargin = Dp(8) });

        var metaView = new TextView(this) { Text = meta, TextSize = 11f };
        metaView.SetTextColor(TextSecondary);
        row.AddView(metaView, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
        return row;
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }

    private async Task OpenConfigEditorAsync()
    {
        try
        {
            if (string.IsNullOrEmpty(_workDir))
                _workDir = await AssetBootstrapper.EnsureConfigExtractedAsync(this);

            var configPath = AssetBootstrapper.GetConfigFilePath(_workDir);
            var json = await Task.Run(() => AssetBootstrapper.ReadConfigJson(_workDir));

            RunOnUiThread(() => ShowTextEditorDialog(configPath, json, showExport: true));
        }
        catch (Exception ex)
        {
            RunOnUiThread(() => Toast.MakeText(this, $"Failed to open Config.json: {ex.Message}", ToastLength.Long)?.Show());
        }
    }

    private async Task OpenTextFileEditorAsync(string filePath)
    {
        try
        {
            if (string.IsNullOrEmpty(_workDir))
                _workDir = await AssetBootstrapper.EnsureConfigExtractedAsync(this);

            var content = await Task.Run(() => AssetBootstrapper.ReadEditableTextFile(_workDir, filePath));
            RunOnUiThread(() => ShowTextEditorDialog(filePath, content, showExport: false));
        }
        catch (Exception ex)
        {
            RunOnUiThread(() => Toast.MakeText(this, $"Failed to open file: {ex.Message}", ToastLength.Long)?.Show());
        }
    }

    private void ShowTextEditorDialog(string filePath, string initialText, bool showExport)
    {
        var fileName = System.IO.Path.GetFileName(filePath);
        var container = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        container.SetBackgroundColor(SurfaceColor);
        container.SetPadding(Dp(16), Dp(14), Dp(16), Dp(14));

        var heading = new TextView(this)
        {
            Text = fileName,
            TextSize = 16f
        };
        heading.SetTextColor(AccentCyan);
        heading.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        container.AddView(heading);

        var pathLabel = new TextView(this)
        {
            Text = filePath,
            TextSize = 11f
        };
        pathLabel.SetTextColor(TextSecondary);
        pathLabel.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        var pathLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        pathLp.TopMargin = Dp(2);
        pathLp.BottomMargin = Dp(10);
        container.AddView(pathLabel, pathLp);

        var errorText = new TextView(this)
        {
            Visibility = ViewStates.Gone,
            TextSize = 12f
        };
        errorText.SetTextColor(Color.White);
        errorText.SetPadding(Dp(10), Dp(8), Dp(10), Dp(8));
        errorText.Background = MakeRoundedDrawable(Color.ParseColor("#4A1E2B"), AccentPink, 8);
        var errLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        errLp.BottomMargin = Dp(8);
        container.AddView(errorText, errLp);

        var editorScroll = new ScrollView(this);
        editorScroll.Background = MakeRoundedDrawable(BgColor, BorderColor, 10);
        editorScroll.SetPadding(Dp(10), Dp(8), Dp(10), Dp(8));
        var editor = new EditText(this)
        {
            Text = initialText,
            TextSize = 11.5f,
            InputType = InputTypes.ClassText | InputTypes.TextFlagMultiLine | InputTypes.TextFlagNoSuggestions,
            Gravity = GravityFlags.Top | GravityFlags.Start
        };
        editor.SetTextColor(TextPrimary);
        editor.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        editor.SetBackgroundColor(Color.Transparent);
        editor.SetHorizontallyScrolling(true);
        editorScroll.AddView(editor, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        var scrollLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(340));
        scrollLp.BottomMargin = Dp(12);
        container.AddView(editorScroll, scrollLp);

        var buttonRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        var closeBtn = MakeSmallButton("Close");
        var saveBtn = MakeActionButton("Save", AccentCyan, Color.ParseColor("#081018"));

        buttonRow.AddView(closeBtn, new LinearLayout.LayoutParams(0, Dp(40), 1f) { RightMargin = Dp(6) });
        if (showExport)
        {
            var exportBtn = MakeSmallButton("Export");
            exportBtn.Click += (_, _) => LaunchConfigExportPicker();
            buttonRow.AddView(exportBtn, new LinearLayout.LayoutParams(0, Dp(40), 1f) { RightMargin = Dp(6) });
        }
        buttonRow.AddView(saveBtn, new LinearLayout.LayoutParams(0, Dp(40), 1.2f));
        container.AddView(buttonRow);

        var dialogBuilder = new AlertDialog.Builder(this);
        dialogBuilder.SetView(container);
        var dialog = dialogBuilder.Create();
        dialog?.SetCanceledOnTouchOutside(false);

        closeBtn.Click += (_, _) => dialog?.Dismiss();
        saveBtn.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(_workDir)) return;
            try
            {
                AssetBootstrapper.SaveEditableTextFile(_workDir, filePath, editor.Text ?? string.Empty);
                RefreshServerMeta();
                var note = ServerForegroundService.CurrentState == ServerRuntimeState.Running
                    ? $"Saved {fileName}. Restart server to apply."
                    : $"Saved {fileName}.";
                Toast.MakeText(this, note, ToastLength.Long)?.Show();
                dialog?.Dismiss();
            }
            catch (Exception ex)
            {
                errorText.Text = ex.Message;
                errorText.Visibility = ViewStates.Visible;
            }
        };

        dialog?.Show();
    }

    private async Task ImportSelectedFileToFolderAsync(Android.Net.Uri uri, string? targetFolder)
    {
        if (_importingConfig) return;
        if (string.IsNullOrEmpty(_workDir))
            _workDir = await AssetBootstrapper.EnsureConfigExtractedAsync(this);

        var destination = string.IsNullOrWhiteSpace(targetFolder)
            ? AssetBootstrapper.GetConfigDirectory(_workDir)
            : targetFolder;

        SetConfigImportBusy(true);
        try
        {
            var (fileName, _, bytes) = await AssetBootstrapper.ImportFileToFolderAsync(this, uri, _workDir, destination);
            RunOnUiThread(() =>
            {
                RefreshServerMeta();
                _onFolderImported?.Invoke();
                var folderName = System.IO.Path.GetFileName(destination);
                var note = ServerForegroundService.CurrentState == ServerRuntimeState.Running
                    ? $"Imported {fileName} ({FormatFileSize(bytes)}) to {folderName}/. Restart server to apply."
                    : $"Imported {fileName} ({FormatFileSize(bytes)}) to {folderName}/.";
                Toast.MakeText(this, note, ToastLength.Long)?.Show();
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                RefreshServerMeta();
                Toast.MakeText(this, $"Import failed: {ex.Message}", ToastLength.Long)?.Show();
            });
        }
        finally
        {
            _pendingImportFolder = null;
            SetConfigImportBusy(false);
        }
    }

    private async Task ImportSelectedConfigAsync(Android.Net.Uri uri)
    {
        if (_importingConfig) return;
        if (string.IsNullOrEmpty(_workDir))
            _workDir = await AssetBootstrapper.EnsureConfigExtractedAsync(this);

        SetConfigImportBusy(true);
        try
        {
            var bytes = await AssetBootstrapper.ImportConfigJsonAsync(this, uri, _workDir);
            RunOnUiThread(() =>
            {
                RefreshServerMeta();
                var note = ServerForegroundService.CurrentState == ServerRuntimeState.Running
                    ? $"Imported Config.json ({bytes / 1024.0:F1} KB). Restart server to apply."
                    : $"Imported Config.json ({bytes / 1024.0:F1} KB).";
                Toast.MakeText(this, note, ToastLength.Long)?.Show();
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                RefreshServerMeta();
                Toast.MakeText(this, $"Config import failed: {ex.Message}", ToastLength.Long)?.Show();
            });
        }
        finally
        {
            SetConfigImportBusy(false);
        }
    }

    private async Task ExportSelectedConfigAsync(Android.Net.Uri uri)
    {
        if (string.IsNullOrEmpty(_workDir))
            _workDir = await AssetBootstrapper.EnsureConfigExtractedAsync(this);

        try
        {
            var bytes = await AssetBootstrapper.ExportConfigJsonAsync(this, uri, _workDir);
            RunOnUiThread(() =>
                Toast.MakeText(this, $"Exported Config.json ({bytes / 1024.0:F1} KB).", ToastLength.Short)?.Show());
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
                Toast.MakeText(this, $"Config export failed: {ex.Message}", ToastLength.Long)?.Show());
        }
    }

    private void SetConfigImportBusy(bool busy)
    {
        _importingConfig = busy;
        RunOnUiThread(() =>
        {
            _importConfigButton.Enabled = !busy;
            _importConfigButton.Text = busy ? "Importing..." : "Import File";
        });
    }

    private bool HasOverlayPermission() =>
        !OperatingSystem.IsAndroidVersionAtLeast(23) || Android.Provider.Settings.CanDrawOverlays(this);

    private void OnFloatingToggleClicked()
    {
        if (FloatingBrowserService.IsRunning)
        {
            var stopIntent = new Intent(this, typeof(FloatingBrowserService));
            stopIntent.SetAction(FloatingBrowserService.ActionStop);
            StartService(stopIntent);
            return;
        }

        var url = _floatingUrlInput.Text ?? FloatingBrowserBookmarks.DefaultUrl;
        OpenFloatingBrowserAt(url);
    }

    private void OpenFloatingBrowserAt(string rawUrl)
    {
        var normalized = FloatingBrowserBookmarks.NormalizeUrl(rawUrl) ?? FloatingBrowserBookmarks.DefaultUrl;
        _floatingUrlInput.Text = normalized;

        if (!HasOverlayPermission())
        {
            _pendingFloatingUrl = normalized;
            Toast.MakeText(this, "Enable 'Display over other apps' to launch the floating browser.", ToastLength.Long)?.Show();
            try
            {
                var permIntent = new Intent(
                    Android.Provider.Settings.ActionManageOverlayPermission,
                    Android.Net.Uri.Parse($"package:{PackageName}"));
                StartActivityForResult(permIntent, RequestOverlayPermission);
            }
            catch
            {
                Toast.MakeText(this, "Open system Settings -> Apps -> Special access -> Display over other apps.", ToastLength.Long)?.Show();
            }
            return;
        }

        StartFloatingBrowserService(normalized);
    }

    private void StartFloatingBrowserService(string url)
    {
        var intent = new Intent(this, typeof(FloatingBrowserService));
        intent.SetAction(FloatingBrowserService.IsRunning
            ? FloatingBrowserService.ActionLoadUrl
            : FloatingBrowserService.ActionStart);
        intent.PutExtra(FloatingBrowserService.ExtraUrl, url);

        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            StartForegroundService(intent);
        else
            StartService(intent);
    }

    private void HandleFloatingRunningChanged(bool _) =>
        RunOnUiThread(RefreshFloatingBrowserCard);

    private void RefreshFloatingBrowserCard()
    {
        var hasPerm = HasOverlayPermission();
        var running = FloatingBrowserService.IsRunning;

        if (!hasPerm)
        {
            _overlayPermStatusText.Text = "Overlay permission required · Tap Launch to enable";
            _overlayPermStatusText.SetTextColor(AmberColor);
        }
        else if (running)
        {
            _overlayPermStatusText.Text = $"Active · {FloatingBrowserBookmarks.GetDisplayHost(FloatingBrowserService.CurrentUrl)}";
            _overlayPermStatusText.SetTextColor(GreenColor);
        }
        else
        {
            _overlayPermStatusText.Text = "Overlay permission allowed · Ready";
            _overlayPermStatusText.SetTextColor(GreenColor);
        }

        if (running)
        {
            _floatingToggleButton.Text = "Stop Floating Browser";
            _floatingToggleButton.Background = MakeRoundedDrawable(AccentPink, AccentPink, 12);
            _floatingToggleButton.SetTextColor(Color.White);
        }
        else
        {
            _floatingToggleButton.Text = hasPerm ? "Launch Floating Browser" : "Grant Permission & Launch";
            _floatingToggleButton.Background = MakeRoundedDrawable(AccentCyan, AccentCyan, 12);
            _floatingToggleButton.SetTextColor(Color.ParseColor("#081018"));
        }

        RefreshFloatingButtonSizeButtons();
    }

    private void OnFloatingButtonSizeClicked(int preset)
    {
        FloatingBrowserBookmarks.SetButtonSizePreset(this, preset);
        RefreshFloatingButtonSizeButtons();

        if (FloatingBrowserService.IsRunning)
        {
            var intent = new Intent(this, typeof(FloatingBrowserService));
            intent.SetAction(FloatingBrowserService.ActionRefreshStyle);
            StartService(intent);
        }

        var spec = FloatingBrowserBookmarks.GetButtonSizeSpec(preset);
        Toast.MakeText(this, $"Floating button size: {spec.FullLabel} ({spec.IconDp}dp)", ToastLength.Short)?.Show();
    }

    private void RefreshFloatingButtonSizeButtons()
    {
        var activePreset = FloatingBrowserBookmarks.GetButtonSizePreset(this);
        var spec = FloatingBrowserBookmarks.GetButtonSizeSpec(activePreset);
        _floatingButtonSizeLabel.Text = $"Button Size ({spec.FullLabel} · {spec.IconDp}dp)";

        for (var i = 0; i < _floatingSizeButtons.Length; i++)
        {
            var active = i == activePreset;
            var btn = _floatingSizeButtons[i];
            btn.Background = active
                ? MakeRoundedDrawable(AccentCyan, AccentCyan, 10)
                : MakeRoundedDrawable(SurfaceAltColor, BorderColor, 10);
            btn.SetTextColor(active ? Color.ParseColor("#081018") : TextPrimary);
        }
    }

    private async Task ImportSelectedResourceAsync(Android.Net.Uri uri)
    {
        if (string.IsNullOrEmpty(_workDir))
            _workDir = await AssetBootstrapper.EnsureConfigExtractedAsync(this);

        SetResourceTransferBusy(true, "Copying Resource.bin (0 MB)...");
        try
        {
            long lastReportedMb = -1;
            var totalBytes = await AssetBootstrapper.ImportResourceBinAsync(this, uri, _workDir, copied =>
            {
                var mb = copied / (1024 * 1024);
                if (mb != lastReportedMb)
                {
                    lastReportedMb = mb;
                    RunOnUiThread(() => _resourceStatusText.Text = $"Copying Resource.bin ({mb} MB)...");
                }
            });

            RunOnUiThread(() =>
            {
                RefreshServerMeta();
                Toast.MakeText(this, $"Imported Resource.bin ({totalBytes / (1024 * 1024)} MB). Restart server if running.", ToastLength.Long)?.Show();
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                RefreshServerMeta();
                Toast.MakeText(this, $"Import failed: {ex.Message}", ToastLength.Long)?.Show();
            });
        }
        finally
        {
            SetResourceTransferBusy(false);
        }
    }

    private async Task DownloadResourceFromUrlAsync()
    {
        if (_importingResource) return;
        if (string.IsNullOrEmpty(_workDir))
            _workDir = await AssetBootstrapper.EnsureConfigExtractedAsync(this);

        var url = (_resourceUrlInput.Text ?? string.Empty).Trim();
        AssetBootstrapper.SetResourceDownloadUrl(_workDir, url);

        SetResourceTransferBusy(true, string.IsNullOrEmpty(url)
            ? "Checking local Downloads for Resource.bin..."
            : "Downloading Resource.bin (0 MB)...");

        try
        {
            var foundLocal = await AssetBootstrapper.TryAutoDetectLocalResourceBinAsync(this, _workDir);
            if (!string.IsNullOrEmpty(foundLocal))
            {
                RunOnUiThread(() =>
                {
                    RefreshServerMeta();
                    Toast.MakeText(this, "Imported Resource.bin from local storage.", ToastLength.Short)?.Show();
                });
                return;
            }

            if (string.IsNullOrWhiteSpace(url))
            {
                RunOnUiThread(() =>
                {
                    RefreshServerMeta();
                    Toast.MakeText(this, "Enter a Resource.bin URL or tap Import File.", ToastLength.Short)?.Show();
                });
                return;
            }

            long lastReportedMb = -1;
            var totalBytes = await AssetBootstrapper.DownloadResourceBinAsync(
                url,
                _workDir,
                (copied, total) =>
                {
                    var mb = copied / (1024 * 1024);
                    if (mb != lastReportedMb)
                    {
                        lastReportedMb = mb;
                        var text = total is > 0
                            ? $"Downloading Resource.bin ({mb} / {total.Value / (1024 * 1024)} MB)..."
                            : $"Downloading Resource.bin ({mb} MB)...";
                        RunOnUiThread(() => _resourceStatusText.Text = text);
                    }
                });

            RunOnUiThread(() =>
            {
                RefreshServerMeta();
                Toast.MakeText(this, $"Downloaded Resource.bin ({totalBytes / (1024.0 * 1024.0):F1} MB).", ToastLength.Long)?.Show();
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                RefreshServerMeta();
                Toast.MakeText(this, $"Auto-download failed: {ex.Message}", ToastLength.Long)?.Show();
            });
        }
        finally
        {
            SetResourceTransferBusy(false);
        }
    }

    private void SetResourceTransferBusy(bool busy, string? statusText = null)
    {
        _importingResource = busy;
        RunOnUiThread(() =>
        {
            _importResourceButton.Enabled = !busy;
            _downloadResourceButton.Enabled = !busy;
            _importResourceButton.Text = busy ? "Working..." : "Import File";
            if (!string.IsNullOrEmpty(statusText))
            {
                _resourceStatusText.Text = statusText;
                _resourceStatusText.SetTextColor(AmberColor);
            }
        });
    }

    private void HandleResourceStatusChanged(string status) =>
        RunOnUiThread(() =>
        {
            _resourceStatusText.Text = status;
            _resourceStatusText.SetTextColor(AmberColor);
        });

    private void SendConsoleCommand()
    {
        var cmd = _commandInput.Text?.Trim();
        if (string.IsNullOrWhiteSpace(cmd)) return;

        if (ServerForegroundService.CurrentState != ServerRuntimeState.Running)
        {
            Toast.MakeText(this, "Start the server first.", ToastLength.Short)?.Show();
            return;
        }

        _commandInput.Text = string.Empty;
        ServerForegroundService.ExecuteCommand(cmd);
    }

    private void LoadWebPath(string path)
    {
        _currentWebPath = path;
        UpdateWebPanelButtons();

        if (ServerForegroundService.CurrentState != ServerRuntimeState.Running)
        {
            _webHintText.Visibility = ViewStates.Visible;
            _webView.Visibility = ViewStates.Gone;
            return;
        }

        _webHintText.Visibility = ViewStates.Gone;
        _webView.Visibility = ViewStates.Visible;
        _webView.LoadUrl($"{GetLoopbackWebBase()}{path}");
    }

    private void OpenCurrentWebInBrowser()
    {
        if (ServerForegroundService.CurrentState != ServerRuntimeState.Running)
        {
            Toast.MakeText(this, "Start the server first.", ToastLength.Short)?.Show();
            return;
        }

        var uri = Android.Net.Uri.Parse($"{GetLoopbackWebBase()}{_currentWebPath}");
        StartActivity(new Intent(Intent.ActionView, uri));
    }

    private string GetLoopbackWebBase()
    {
        var port = 21000;
        if (!string.IsNullOrEmpty(_workDir))
        {
            try { port = AssetBootstrapper.LoadOrCreateConfig(_workDir).HttpServer.Port; }
            catch { /* default 21000 */ }
        }
        return $"http://127.0.0.1:{port}";
    }

    private void UpdateWebPanelButtons()
    {
        var isPlayer = _currentWebPath.StartsWith("/player", StringComparison.Ordinal);
        _playerTabBtn.Background = MakeRoundedDrawable(isPlayer ? AccentCyan : SurfaceColor, BorderColor, 8);
        _playerTabBtn.SetTextColor(isPlayer ? Color.ParseColor("#081018") : TextPrimary);
        _adminTabBtn.Background = MakeRoundedDrawable(!isPlayer ? AccentCyan : SurfaceColor, BorderColor, 8);
        _adminTabBtn.SetTextColor(!isPlayer ? Color.ParseColor("#081018") : TextPrimary);
    }

    private void SwitchTab(int index)
    {
        _activeTab = index;
        _serverView.Visibility = index == 0 ? ViewStates.Visible : ViewStates.Gone;
        _consoleView.Visibility = index == 1 ? ViewStates.Visible : ViewStates.Gone;
        _webViewContainer.Visibility = index == 2 ? ViewStates.Visible : ViewStates.Gone;

        for (var i = 0; i < _tabButtons.Length; i++)
        {
            var selected = i == index;
            _tabButtons[i].SetTextColor(selected ? AccentCyan : TextSecondary);
            _tabButtons[i].Background = MakeRoundedDrawable(selected ? SurfaceAltColor : SurfaceColor, selected ? AccentCyan : Color.Transparent, 10);
        }

        if (index == 2 && ServerForegroundService.CurrentState == ServerRuntimeState.Running && _webView.Url == null)
            LoadWebPath(_currentWebPath);
    }

    private void HandleStateChanged(ServerRuntimeState state) =>
        RunOnUiThread(() => UpdateUiForState(state));

    private void HandleLogAdded(string line) =>
        RunOnUiThread(() =>
        {
            var current = _logTextView.Text ?? string.Empty;
            var updated = string.IsNullOrEmpty(current) ? line : $"{current}\n{line}";
            if (updated.Length > 80_000)
                updated = updated[^60_000..];
            _logTextView.Text = updated;
            if (_autoScroll)
                _logScrollView.Post(() => _logScrollView.FullScroll(FocusSearchDirection.Down));
        });

    private void RefreshLogView()
    {
        var lines = ServerForegroundService.GetLogSnapshot();
        _logTextView.Text = string.Join('\n', lines);
        if (_autoScroll)
            _logScrollView.Post(() => _logScrollView.FullScroll(FocusSearchDirection.Down));
    }

    private void RefreshServerMeta()
    {
        if (string.IsNullOrEmpty(_workDir)) return;

        var cfg = AssetBootstrapper.LoadOrCreateConfig(_workDir);
        _dispatchInfoText.Text = cfg.HttpServer.GetDisplayAddress();
        _gatewayInfoText.Text = cfg.GameServer.GetDisplayAddress();
        _adminKeyText.Text = cfg.MuipServer.AdminKey;

        var lan = string.Equals(cfg.HttpServer.BindAddress, "0.0.0.0", StringComparison.Ordinal);
        if (_lanSwitch.Checked != lan)
            _lanSwitch.Checked = lan;

        if (!_resourceUrlInput.HasFocus &&
            !string.Equals(_resourceUrlInput.Text ?? string.Empty, cfg.Path.ResourceDownloadUrl ?? string.Empty, StringComparison.Ordinal))
        {
            _resourceUrlInput.Text = cfg.Path.ResourceDownloadUrl ?? string.Empty;
        }

        var (exists, sizeBytes) = AssetBootstrapper.GetResourceBinInfo(_workDir);
        if (exists)
        {
            var mb = sizeBytes / (1024.0 * 1024.0);
            _resourceStatusText.Text = $"Ready · {mb:F1} MB (Config/Resource.bin)";
            _resourceStatusText.SetTextColor(GreenColor);
        }
        else
        {
            _resourceStatusText.Text = "Missing · Add URL, put in Downloads, or tap Import File.";
            _resourceStatusText.SetTextColor(AmberColor);
        }

        var configDir = AssetBootstrapper.GetConfigDirectory(_workDir);
        var (dirExists, folderCount, fileCount) = AssetBootstrapper.GetConfigFolderSummary(_workDir);
        _configPathText.Text = configDir;
        if (dirExists)
        {
            var folderWord = folderCount == 1 ? "folder" : "folders";
            var fileWord = fileCount == 1 ? "file" : "files";
            _configStatusText.Text = $"Ready · {folderCount} {folderWord}, {fileCount} {fileWord}";
            _configStatusText.SetTextColor(GreenColor);
        }
        else
        {
            _configStatusText.Text = "Not created yet · Tap Open Folder to initialize.";
            _configStatusText.SetTextColor(AmberColor);
        }
    }

    private void UpdateUiForState(ServerRuntimeState state)
    {
        RefreshServerMeta();

        var (badgeText, badgeColor) = state switch
        {
            ServerRuntimeState.Starting => ("STARTING", AmberColor),
            ServerRuntimeState.Running => ("RUNNING", GreenColor),
            ServerRuntimeState.Stopping => ("STOPPING", AmberColor),
            ServerRuntimeState.Faulted => ("FAULTED", AccentPink),
            _ => ("STOPPED", TextSecondary)
        };
        _statusBadge.Text = badgeText;
        _statusBadge.SetTextColor(badgeColor);

        switch (state)
        {
            case ServerRuntimeState.Starting:
                _startStopButton.Text = "Starting...";
                _startStopButton.Enabled = false;
                _startStopButton.Background = MakeRoundedDrawable(SurfaceAltColor, BorderColor, 12);
                _startStopButton.SetTextColor(TextSecondary);
                break;
            case ServerRuntimeState.Running:
                _startStopButton.Text = "Stop Server";
                _startStopButton.Enabled = true;
                _startStopButton.Background = MakeRoundedDrawable(AccentPink, AccentPink, 12);
                _startStopButton.SetTextColor(Color.White);
                _dispatchInfoText.Text = ServerForegroundService.DispatchUrl;
                _gatewayInfoText.Text = ServerForegroundService.GatewayAddress;
                _adminKeyText.Text = ServerForegroundService.AdminKey;
                if (_activeTab == 2 && _webView.Url == null)
                    LoadWebPath(_currentWebPath);
                break;
            case ServerRuntimeState.Stopping:
                _startStopButton.Text = "Stopping...";
                _startStopButton.Enabled = false;
                _startStopButton.Background = MakeRoundedDrawable(SurfaceAltColor, BorderColor, 12);
                _startStopButton.SetTextColor(TextSecondary);
                break;
            default:
                _startStopButton.Text = "Start Server";
                _startStopButton.Enabled = true;
                _startStopButton.Background = MakeRoundedDrawable(AccentCyan, AccentCyan, 12);
                _startStopButton.SetTextColor(Color.ParseColor("#081018"));
                break;
        }

        if (state == ServerRuntimeState.Faulted && !string.IsNullOrWhiteSpace(ServerForegroundService.CurrentError))
        {
            _errorBannerText.Text = ServerForegroundService.CurrentError;
            _errorBannerText.Visibility = ViewStates.Visible;
        }
        else if (state != ServerRuntimeState.Stopped)
        {
            _errorBannerText.Visibility = ViewStates.Gone;
        }
    }

    private LinearLayout CreateCard(string title)
    {
        var card = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        ((LinearLayout.LayoutParams)card.LayoutParameters!).BottomMargin = Dp(12);
        card.SetPadding(Dp(14), Dp(14), Dp(14), Dp(14));
        card.Background = MakeRoundedDrawable(SurfaceColor, BorderColor, 14);

        var titleView = new TextView(this)
        {
            Text = title,
            TextSize = 14f
        };
        titleView.SetTextColor(AccentCyan);
        titleView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        lp.BottomMargin = Dp(8);
        card.AddView(titleView, lp);
        return card;
    }

    private TextView AddCardInfoRow(LinearLayout card, string label, string value)
    {
        var row = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        };
        row.SetPadding(0, Dp(4), 0, Dp(4));

        var lbl = new TextView(this) { Text = label, TextSize = 12.5f };
        lbl.SetTextColor(TextSecondary);

        var val = new TextView(this) { Text = value, TextSize = 12.5f, Gravity = GravityFlags.End };
        val.SetTextColor(TextPrimary);
        val.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);

        row.AddView(lbl, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        row.AddView(val, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
        card.AddView(row);
        return val;
    }

    private Button CreateTabButton(string label, int index)
    {
        var btn = new Button(this)
        {
            Text = label,
            TextSize = 13f,
            LayoutParameters = new LinearLayout.LayoutParams(0, Dp(42), 1f)
        };
        btn.SetAllCaps(false);
        btn.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        btn.Click += (_, _) => SwitchTab(index);
        return btn;
    }

    private Button MakeActionButton(string text, Color bg, Color fg, Color? stroke = null)
    {
        var btn = new Button(this)
        {
            Text = text,
            TextSize = 14f
        };
        btn.SetAllCaps(false);
        btn.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        btn.SetTextColor(fg);
        btn.Background = MakeRoundedDrawable(bg, stroke ?? bg, 12);
        return btn;
    }

    private Button MakeSmallButton(string text)
    {
        var btn = new Button(this)
        {
            Text = text,
            TextSize = 12f
        };
        btn.SetAllCaps(false);
        btn.SetTextColor(TextPrimary);
        btn.SetPadding(Dp(12), Dp(6), Dp(12), Dp(6));
        btn.SetMinimumWidth(0);
        btn.SetMinimumHeight(0);
        btn.Background = MakeRoundedDrawable(SurfaceAltColor, BorderColor, 8);
        return btn;
    }

    private void CopyToClipboard(string label, string text)
    {
        var cm = GetSystemService(ClipboardService) as Android.Content.ClipboardManager;
        if (cm != null)
        {
            cm.PrimaryClip = ClipData.NewPlainText(label, text);
            Toast.MakeText(this, $"{label} copied", ToastLength.Short)?.Show();
        }
    }

    private GradientDrawable MakeRoundedDrawable(Color fill, Color stroke, int radiusDp)
    {
        var drawable = new GradientDrawable();
        drawable.SetColor(fill);
        drawable.SetCornerRadius(Dp(radiusDp));
        drawable.SetStroke(Dp(1), stroke);
        return drawable;
    }

    private int Dp(int dp) =>
        (int)TypedValue.ApplyDimension(ComplexUnitType.Dip, dp, Resources?.DisplayMetrics);

    private sealed class LocalWebViewClient : WebViewClient
    {
        public override bool ShouldOverrideUrlLoading(Android.Webkit.WebView? view, IWebResourceRequest? request) => false;
    }
}
