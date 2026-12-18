using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Text;
using Android.Util;
using Android.Views;
using Android.Views.InputMethods;
using Android.Webkit;
using Android.Widget;
using Color = Android.Graphics.Color;
using View = Android.Views.View;

namespace Armchro.Mobile;

/// <summary>The browser window: tab strip, toolbar, find bar and the tabs' web views.</summary>
[Activity(
    Name = "com.armchro.browser.MainActivity",
    Label = "Armchro",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTask,
    Theme = "@style/ArmchroTheme",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout
                           | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden | ConfigChanges.Keyboard
                           | ConfigChanges.UiMode | ConfigChanges.Navigation | ConfigChanges.Density,
    WindowSoftInputMode = SoftInput.AdjustResize)]
[IntentFilter(new[] { Intent.ActionView }, Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable }, DataSchemes = new[] { "http", "https" })]
public sealed partial class MainActivity : Activity
{
    private const int Match = ViewGroup.LayoutParams.MatchParent;
    private const int Wrap = ViewGroup.LayoutParams.WrapContent;

    private MobileServices _services = null!;
    private ThemeStyle _style = null!;
    private LinearLayout _root = null!;
    private LinearLayout _tabRow = null!;
    private HorizontalScrollView _tabScroll = null!;
    private LinearLayout _tabStrip = null!;
    private TextView _newTabButton = null!;
    private LinearLayout _toolbar = null!;
    private TextView _backButton = null!;
    private LinearLayout _addressBox = null!;
    private TextView _securityIcon = null!;
    private EditText _address = null!;
    private TextView _shield = null!;
    private TextView _reloadButton = null!;
    private TextView _menuButton = null!;
    private LinearLayout _findBar = null!;
    private EditText _findText = null!;
    private TextView _findCount = null!;
    private readonly List<TextView> _findButtons = new();
    private ProgressBar _progress = null!;
    private FrameLayout _content = null!;
    private ListView _suggestionList = null!;
    private SuggestionAdapter _suggestions = null!;
    private bool _settingAddressText;
    private Java.Lang.Runnable? _saveRunnable;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _services = MobileServices.Get(FilesDir!.AbsolutePath);
        _services.SettingsSaved += OnSettingsSaved;
#if DEBUG
        WebView.SetWebContentsDebuggingEnabled(true);
#endif
        CookieManager.Instance?.SetAcceptCookie(true);
        _style = new ThemeStyle(_services.Theme, Resources!.DisplayMetrics!.Density);
        BuildLayout();
        SetupWindow();
        ApplyTheme();
        RegisterBackHandling();
        RestoreTabs(Intent);
        _services.StartFilterUpdates();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (IntentUrl(intent) is { } url)
        {
            CreateTab(url, select: true, opener: null);
        }
    }

    protected override void OnStart()
    {
        base.OnStart();
        _active?.View.ResumeTimers();
    }

    protected override void OnResume()
    {
        base.OnResume();
        _active?.View.OnResume();
    }

    protected override void OnPause()
    {
        _active?.View.OnPause();
        SaveSessionNow();
        CookieManager.Instance?.Flush();
        base.OnPause();
    }

    protected override void OnStop()
    {
        // Stops JavaScript timers of all tabs while Armchro is in the background (saves battery).
        _active?.View.PauseTimers();
        base.OnStop();
    }

    protected override void OnDestroy()
    {
        _services.SettingsSaved -= OnSettingsSaved;
        if (IsFinishing)
        {
            foreach (var tab in _tabs)
            {
                tab.View.Destroy();
            }
        }

        base.OnDestroy();
    }

    private int Dp(double value) => _style?.Dp(value) ?? (int)Math.Round(value * Resources!.DisplayMetrics!.Density);

    private void BuildLayout()
    {
        _root = new LinearLayout(this) { Orientation = Orientation.Vertical };

        // Tab strip
        _tabRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _tabScroll = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false };
        _tabStrip = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _tabStrip.SetGravity(GravityFlags.CenterVertical);
        _tabStrip.SetPadding(Dp(4), 0, Dp(4), 0);
        _tabScroll.AddView(_tabStrip, new FrameLayout.LayoutParams(Wrap, Match));
        _tabRow.AddView(_tabScroll, new LinearLayout.LayoutParams(0, Match, 1f));
        _newTabButton = IconButton("+", "New tab", () =>
        {
            CreateTab(null, select: true, opener: null);
            FocusAddressBar();
        }, 24);
        _tabRow.AddView(_newTabButton, new LinearLayout.LayoutParams(Dp(48), Match));
        _root.AddView(_tabRow, new LinearLayout.LayoutParams(Match, _style.TabHeight));

        // Toolbar
        _toolbar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _toolbar.SetGravity(GravityFlags.CenterVertical);
        _toolbar.SetPadding(Dp(2), 0, Dp(2), 0);
        _backButton = IconButton("←", "Back", GoBack);
        _toolbar.AddView(_backButton, new LinearLayout.LayoutParams(Dp(44), Match));

        _addressBox = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _addressBox.SetGravity(GravityFlags.CenterVertical);
        _addressBox.SetPadding(Dp(12), 0, Dp(4), 0);
        _securityIcon = new TextView(this) { TextSize = 13 };
        _securityIcon.Click += (_, _) => ShowSiteInfo();
        _addressBox.AddView(_securityIcon, new LinearLayout.LayoutParams(Wrap, Wrap) { RightMargin = Dp(6) });
        _address = new EditText(this)
        {
            Hint = "Search or type address",
            InputType = InputTypes.ClassText | InputTypes.TextVariationUri,
            ImeOptions = ImeAction.Go | (ImeAction)ImeFlags.NoExtractUi,
            Background = null,
            TextSize = 15,
            ContentDescription = "Address and search bar",
        };
        _address.SetSingleLine(true);
        _address.SetSelectAllOnFocus(true);
        _address.SetPadding(0, 0, 0, 0);
        _address.EditorAction += (_, e) =>
        {
            var enter = e.Event is { KeyCode: Keycode.Enter, Action: KeyEventActions.Down };
            e.Handled = e.ActionId is ImeAction.Go or ImeAction.Done or ImeAction.Search || enter;
            if (e.Handled)
            {
                NavigateFromAddressBar();
            }
        };
        _address.FocusChange += (_, e) => OnAddressFocusChanged(e.HasFocus);
        _address.TextChanged += (_, _) =>
        {
            if (!_settingAddressText && _address.HasFocus)
            {
                UpdateSuggestions(_address.Text ?? string.Empty);
            }
        };
        _addressBox.AddView(_address, new LinearLayout.LayoutParams(0, Match, 1f));
        _shield = new TextView(this) { TextSize = 13, Gravity = GravityFlags.Center, ContentDescription = "Blocked ads and trackers" };
        _shield.SetPadding(Dp(8), 0, Dp(8), 0);
        _shield.Click += (_, _) => ShowShieldDialog();
        _addressBox.AddView(_shield, new LinearLayout.LayoutParams(Wrap, Match));
        _toolbar.AddView(_addressBox, new LinearLayout.LayoutParams(0, Dp(40), 1f) { LeftMargin = Dp(2), RightMargin = Dp(2) });

        _reloadButton = IconButton("↻", "Reload", ReloadOrStop);
        _toolbar.AddView(_reloadButton, new LinearLayout.LayoutParams(Dp(44), Match));
        _menuButton = IconButton("⋮", "Menu", ShowMainMenu);
        _toolbar.AddView(_menuButton, new LinearLayout.LayoutParams(Dp(40), Match));
        _root.AddView(_toolbar, new LinearLayout.LayoutParams(Match, _style.BarHeight));

        // Find bar (replaces the toolbar while open)
        _findBar = new LinearLayout(this) { Orientation = Orientation.Horizontal, Visibility = ViewStates.Gone };
        _findBar.SetGravity(GravityFlags.CenterVertical);
        _findBar.SetPadding(Dp(12), 0, Dp(2), 0);
        _findText = new EditText(this) { Hint = "Find in page", Background = null, TextSize = 15, InputType = InputTypes.ClassText };
        _findText.SetSingleLine(true);
        _findText.TextChanged += (_, _) =>
        {
            var text = _findText.Text ?? string.Empty;
            if (text.Length == 0)
            {
                _active?.View.ClearMatches();
                _findCount!.Text = string.Empty;
            }
            else
            {
                _active?.View.FindAllAsync(text);
            }
        };
        _findBar.AddView(_findText, new LinearLayout.LayoutParams(0, Match, 1f));
        _findCount = new TextView(this) { TextSize = 13 };
        _findBar.AddView(_findCount, new LinearLayout.LayoutParams(Wrap, Wrap) { RightMargin = Dp(4) });
        foreach (var (glyph, description, action) in new (string, string, Action)[]
                 {
                     ("▲", "Previous match", () => _active?.View.FindNext(false)),
                     ("▼", "Next match", () => _active?.View.FindNext(true)),
                     ("✕", "Close find bar", HideFind),
                 })
        {
            var button = IconButton(glyph, description, action, 16);
            _findButtons.Add(button);
            _findBar.AddView(button, new LinearLayout.LayoutParams(Dp(42), Match));
        }

        _root.AddView(_findBar, new LinearLayout.LayoutParams(Match, _style.BarHeight));

        _progress = new ProgressBar(this, null, Android.Resource.Attribute.ProgressBarStyleHorizontal) { Max = 100, Indeterminate = false };
        _root.AddView(_progress, new LinearLayout.LayoutParams(Match, Dp(2)));

        _content = new FrameLayout(this);
        _root.AddView(_content, new LinearLayout.LayoutParams(Match, 0, 1f));

        _suggestions = new SuggestionAdapter(this);
        _suggestionList = new ListView(this) { Visibility = ViewStates.Gone, DividerHeight = 0, Adapter = _suggestions };
        _suggestionList.ItemClick += (_, e) =>
        {
            var item = _suggestions[e.Position];
            CommitAddressBar();
            if (_active is { } tab)
            {
                Load(tab, item.Url);
            }
        };
        _content.AddView(_suggestionList, new FrameLayout.LayoutParams(Match, Wrap, GravityFlags.Top));

        SetContentView(_root);
    }

    private TextView IconButton(string glyph, string description, Action onClick, float textSize = 20)
    {
        var button = new TextView(this)
        {
            Text = glyph,
            Gravity = GravityFlags.Center,
            TextSize = textSize,
            ContentDescription = description,
            Clickable = true,
            Focusable = true,
        };
        var value = new TypedValue();
        if (Theme!.ResolveAttribute(Android.Resource.Attribute.SelectableItemBackgroundBorderless, value, true))
        {
            button.SetBackgroundResource(value.ResourceId);
        }

        button.Click += (_, _) => onClick();
        return button;
    }

    private void SetupWindow()
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
        {
            // Draw behind the status and navigation bars (required from Android 15) and keep the
            // interface clear of them, the camera cut-out and the keyboard with padding.
            Window!.SetDecorFitsSystemWindows(false);
            _root.SetOnApplyWindowInsetsListener(new InsetsListener((view, insets) =>
            {
                var bars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
                var ime = insets.GetInsets(WindowInsets.Type.Ime());
                view.SetPadding(bars.Left, bars.Top, bars.Right, Math.Max(bars.Bottom, ime.Bottom));
                return WindowInsets.Consumed!;
            }));
        }
    }

    private void ApplySystemBars()
    {
        var window = Window!;
        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
        {
            window.SetStatusBarColor(Color.Transparent);
            window.SetNavigationBarColor(Color.Transparent);
            const int lightBars = 8 | 16; // APPEARANCE_LIGHT_STATUS_BARS | APPEARANCE_LIGHT_NAVIGATION_BARS
            window.InsetsController?.SetSystemBarsAppearance(_style.IsDark ? 0 : lightBars, lightBars);
        }
        else
        {
            window.SetStatusBarColor(_style.Frame);
            window.SetNavigationBarColor(_style.Frame);
            if (Build.VERSION.SdkInt >= BuildVersionCodes.M)
            {
                var flags = (SystemUiFlags)(int)window.DecorView.SystemUiVisibility;
                flags = _style.IsDark ? flags & ~SystemUiFlags.LightStatusBar : flags | SystemUiFlags.LightStatusBar;
                window.DecorView.SystemUiVisibility = (StatusBarVisibility)(int)flags;
            }
        }
    }

    /// <summary>Applies the selected Armchro theme to the whole interface (also used after a theme change).</summary>
    public void ApplyTheme()
    {
        _style = new ThemeStyle(_services.Theme, Resources!.DisplayMetrics!.Density);
        _root.Background = _style.FrameBackground();
        _tabRow.LayoutParameters!.Height = _style.TabHeight;
        _toolbar.LayoutParameters!.Height = _style.BarHeight;
        _findBar.LayoutParameters!.Height = _style.BarHeight;
        _root.RequestLayout();

        foreach (var button in new[] { _newTabButton, _backButton, _reloadButton, _menuButton }.Concat(_findButtons))
        {
            button.SetTextColor(_style.Text);
        }

        var pill = _style.Theme.Corners == Armchro.Core.Themes.CornerStyle.Rounded ? Dp(20) : _style.CornerRadius;
        _addressBox.Background = _style.Rounded(_style.Surface, pill, _style.Glow ? ThemeStyle.WithAlpha(_style.Accent, 0.55) : _style.Border);
        foreach (var edit in new[] { _address, _findText })
        {
            edit.SetTextColor(_style.Text);
            edit.SetHintTextColor(_style.TextMuted);
            edit.SetHighlightColor(ThemeStyle.WithAlpha(_style.Accent, 0.35));
        }

        _findCount.SetTextColor(_style.TextMuted);
        _shield.SetTextColor(_style.Accent);

        var track = new ColorDrawable(Color.Transparent);
        var bar = new ClipDrawable(new ColorDrawable(_style.Accent), GravityFlags.Left, ClipDrawableOrientation.Horizontal);
        var layers = new LayerDrawable(new Drawable[] { track, bar });
        layers.SetId(0, Android.Resource.Id.Background);
        layers.SetId(1, Android.Resource.Id.Progress);
        _progress.ProgressDrawable = layers;

        _content.SetBackgroundColor(_style.PageBackground);
        _suggestionList.Background = _style.Rounded(_style.Surface, 0);
        _suggestionList.Elevation = Dp(6);
        _suggestions.Style = _style;
        _suggestions.NotifyDataSetChanged();

        foreach (var tab in _tabs)
        {
            StyleChip(tab);
            UpdatePageBackground(tab);
            if (tab.IsNewTabPage)
            {
                ShowNewTabPage(tab);
            }
        }

        ApplySystemBars();
        UpdateToolbar();
    }

    private void SetAddressText(string text)
    {
        _settingAddressText = true;
        _address.Text = text;
        _settingAddressText = false;
    }

    private static string DisplayUrl(string url)
    {
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = url[8..];
        }

        return url.EndsWith('/') && url.IndexOf('/') == url.Length - 1 ? url[..^1] : url;
    }

    private void UpdateToolbar()
    {
        var tab = _active;
        if (tab is null || _address is null)
        {
            return;
        }

        if (!_address.HasFocus)
        {
            SetAddressText(tab.IsNewTabPage ? string.Empty : DisplayUrl(tab.Url));
        }

        var canGoBack = tab.View.CanGoBack() || tab.Opener is not null;
        _backButton.Enabled = canGoBack;
        _backButton.Alpha = canGoBack ? 1f : 0.35f;
        _reloadButton.Text = tab.Loading ? "✕" : "↻";
        _reloadButton.ContentDescription = tab.Loading ? "Stop loading" : "Reload";

        if (_address.HasFocus || tab.IsNewTabPage || tab.Url.Length == 0)
        {
            _securityIcon.Visibility = ViewStates.Gone;
        }
        else
        {
            var secure = tab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            _securityIcon.Visibility = ViewStates.Visible;
            _securityIcon.Text = secure ? "🔒" : "⚠";
            _securityIcon.SetTextColor(secure ? _style.Success : _style.Warning);
            _securityIcon.ContentDescription = secure ? "Secure connection" : "Not secure";
        }

        UpdateShield();
        UpdateProgress();
    }

    private void UpdateShield()
    {
        var tab = _active;
        if (tab is null || tab.IsNewTabPage || !MobileServices.IsWebUrl(tab.Url) || _address.HasFocus)
        {
            _shield.Visibility = ViewStates.Gone;
            return;
        }

        _shield.Visibility = ViewStates.Visible;
        var paused = _services.IsAllowlisted(tab.PageHost) || !_services.Settings.Privacy.BlockingEnabled;
        var count = tab.BlockedCount;
        _shield.Text = paused ? "🛡 off" : count > 0 ? $"🛡 {count}" : "🛡";
        _shield.SetTextColor(paused ? _style.TextMuted : _style.Accent);
    }

    private void UpdateProgress()
    {
        var tab = _active;
        var show = tab is not null && tab.Loading && tab.Progress < 100;
        _progress.Visibility = show ? ViewStates.Visible : ViewStates.Invisible;
        _progress.Progress = tab?.Progress ?? 0;
    }

    private void OnAddressFocusChanged(bool focused)
    {
        if (focused)
        {
            var tab = _active;
            SetAddressText(tab is null || tab.IsNewTabPage ? string.Empty : tab.Url);
            _address.SelectAll();
        }
        else
        {
            HideSuggestions();
        }

        UpdateToolbar();
    }

    public void FocusAddressBar()
    {
        HideFind();
        _address.RequestFocus();
        _address.SelectAll();
        ShowKeyboard(_address);
    }

    private void CommitAddressBar()
    {
        HideSuggestions();
        HideKeyboard();
        _address.ClearFocus();
        _content.RequestFocus();
    }

    private void ShowKeyboard(View view)
    {
        view.Post(() =>
        {
            var imm = (InputMethodManager?)GetSystemService(InputMethodService);
            imm?.ShowSoftInput(view, ShowFlags.Implicit);
        });
    }

    private void HideKeyboard()
    {
        var imm = (InputMethodManager?)GetSystemService(InputMethodService);
        imm?.HideSoftInputFromWindow(_root.WindowToken, HideSoftInputFlags.None);
    }

    private void ShowFind()
    {
        _toolbar.Visibility = ViewStates.Gone;
        _findBar.Visibility = ViewStates.Visible;
        _findText.Text = string.Empty;
        _findCount.Text = string.Empty;
        _findText.RequestFocus();
        ShowKeyboard(_findText);
    }

    private void HideFind()
    {
        if (_findBar.Visibility != ViewStates.Visible)
        {
            return;
        }

        _findBar.Visibility = ViewStates.Gone;
        _toolbar.Visibility = ViewStates.Visible;
        _active?.View.ClearMatches();
        HideKeyboard();
    }

    private void OnFindResult(BrowserTab tab, int active, int count, bool done)
    {
        if (tab == _active && _findBar.Visibility == ViewStates.Visible)
        {
            _findCount.Text = count == 0 ? (done ? "0/0" : string.Empty) : $"{active + 1}/{count}";
        }
    }

    private void Toast(string text, bool longer = false)
        => Android.Widget.Toast.MakeText(this, text, longer ? ToastLength.Long : ToastLength.Short)?.Show();

    // ---- Back navigation ----

    private void RegisterBackHandling()
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu)
        {
            OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, new BackCallback(HandleBack));
        }
    }

    public override void OnBackPressed() => HandleBack(); // Android 12 and older

    private void HandleBack()
    {
        if (_fullscreenView is not null)
        {
            HideFullscreen();
            return;
        }

        if (_findBar.Visibility == ViewStates.Visible)
        {
            HideFind();
            return;
        }

        if (_address.HasFocus || _suggestionList.Visibility == ViewStates.Visible)
        {
            CommitAddressBar();
            return;
        }

        GoBack(minimizeWhenDone: true);
    }

    private void GoBack() => GoBack(minimizeWhenDone: false);

    private void GoBack(bool minimizeWhenDone)
    {
        var tab = _active;
        if (tab is null)
        {
            return;
        }

        if (tab.View.CanGoBack())
        {
            tab.View.GoBack();
        }
        else if (tab.Opener is not null)
        {
            CloseTab(tab);
        }
        else if (minimizeWhenDone)
        {
            MoveTaskToBack(true);
        }
    }

    private void ReloadOrStop()
    {
        var tab = _active;
        if (tab is null)
        {
            return;
        }

        if (tab.Loading)
        {
            tab.View.StopLoading();
            tab.Loading = false;
        }
        else if (tab.IsNewTabPage)
        {
            ShowNewTabPage(tab);
        }
        else
        {
            tab.View.Reload();
        }

        UpdateToolbar();
    }

    // ---- Full screen video ----

    private View? _fullscreenView;
    private WebChromeClient.ICustomViewCallback? _fullscreenCallback;

    public void ShowFullscreen(View view, WebChromeClient.ICustomViewCallback callback)
    {
        if (_fullscreenView is not null)
        {
            callback.OnCustomViewHidden();
            return;
        }

        _fullscreenView = view;
        _fullscreenCallback = callback;
        view.SetBackgroundColor(Color.Black);
        ((FrameLayout)Window!.DecorView).AddView(view, new FrameLayout.LayoutParams(Match, Match));
        SetSystemBarsHidden(true);
    }

    public void HideFullscreen()
    {
        if (_fullscreenView is null)
        {
            return;
        }

        ((FrameLayout)Window!.DecorView).RemoveView(_fullscreenView);
        _fullscreenView = null;
        _fullscreenCallback?.OnCustomViewHidden();
        _fullscreenCallback = null;
        SetSystemBarsHidden(false);
    }

    private void SetSystemBarsHidden(bool hidden)
    {
        var window = Window!;
        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
        {
            var controller = window.InsetsController;
            if (controller is null)
            {
                return;
            }

            if (hidden)
            {
                controller.SystemBarsBehavior = 2; // BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
                controller.Hide(WindowInsets.Type.SystemBars());
            }
            else
            {
                controller.Show(WindowInsets.Type.SystemBars());
            }
        }
        else
        {
            var flags = hidden
                ? SystemUiFlags.Fullscreen | SystemUiFlags.HideNavigation | SystemUiFlags.ImmersiveSticky | SystemUiFlags.LayoutStable
                : SystemUiFlags.Visible;
            window.DecorView.SystemUiVisibility = (StatusBarVisibility)(int)flags;
            if (!hidden)
            {
                ApplySystemBars();
            }
        }
    }

    // ---- Session ----

    private void SaveSessionSoon()
    {
        _saveRunnable ??= new Java.Lang.Runnable(SaveSessionNow);
        _root.RemoveCallbacks(_saveRunnable);
        _root.PostDelayed(_saveRunnable, 1500);
    }

    private void SaveSessionNow()
    {
        if (_services is null)
        {
            return;
        }

        var saved = new List<Armchro.Core.Sessions.TabSession>();
        var activeIndex = 0;
        foreach (var tab in _tabs)
        {
            var url = tab.PendingUrl ?? tab.Url;
            if (tab.IsNewTabPage || !MobileServices.IsWebUrl(url))
            {
                continue;
            }

            if (tab == _active)
            {
                activeIndex = saved.Count;
            }

            saved.Add(new Armchro.Core.Sessions.TabSession { Url = url, Title = tab.Title });
        }

        _services.Enqueue(() => _services.SaveSession(saved, activeIndex));
    }

    private static string? IntentUrl(Intent? intent)
    {
        if (intent?.Action == Intent.ActionView && MobileServices.IsWebUrl(intent.DataString))
        {
            return intent.DataString;
        }

        return null;
    }

    private void RestoreTabs(Intent? intent)
    {
        var restored = false;
        var general = _services.Settings.General;
        if (general.StartupBehavior == Armchro.Core.Settings.StartupBehavior.RestoreSession)
        {
            var window = _services.LoadSession().Windows.FirstOrDefault();
            if (window is { Tabs.Count: > 0 })
            {
                foreach (var saved in window.Tabs)
                {
                    var tab = CreateTab(null, select: false, opener: null, deferredUrl: saved.Url);
                    tab.Title = saved.Title;
                    StyleChip(tab);
                }

                SelectTab(_tabs[Math.Clamp(window.ActiveIndex, 0, _tabs.Count - 1)]);
                restored = true;
            }
        }

        if (IntentUrl(intent) is { } url)
        {
            CreateTab(url, select: true, opener: null);
        }
        else if (!restored)
        {
            var home = general.StartupBehavior == Armchro.Core.Settings.StartupBehavior.OpenHomepage && MobileServices.IsWebUrl(general.HomepageUrl)
                ? general.HomepageUrl
                : null;
            CreateTab(home, select: true, opener: null);
        }
    }
}

public sealed class InsetsListener : Java.Lang.Object, View.IOnApplyWindowInsetsListener
{
    private readonly Func<View, WindowInsets, WindowInsets> _apply;

    public InsetsListener(Func<View, WindowInsets, WindowInsets> apply) => _apply = apply;

    public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets) => _apply(v, insets);
}

public sealed class BackCallback : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
{
    private readonly Action _onBack;

    public BackCallback(Action onBack) => _onBack = onBack;

    public void OnBackInvoked() => _onBack();
}
