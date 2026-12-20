#if ARMCHRO_TESTHOOKS
using System.IO;
using System.Text.Json.Nodes;
using Armchro.App.Browser;
using Armchro.Core.Security;

namespace Armchro.App.Windows;

/// <summary>Test-build-only access to tab operations for tests/Armchro.E2E (see Testing/TestHooks.cs).</summary>
public partial class MainWindow
{
    internal JsonObject TestDescribe(int index) => new()
    {
        ["index"] = index,
        ["profile"] = Context.Info.Id,
        ["private"] = IsPrivate,
        ["closing"] = IsClosing,
        ["activeTab"] = _activeTab is null ? -1 : Tabs.IndexOf(_activeTab),
        ["tabs"] = new JsonArray(Tabs.Select((t, i) => (JsonNode)new JsonObject
        {
            ["index"] = i,
            ["url"] = t.Url,
            ["pendingUrl"] = t.PendingUrl,
            ["title"] = t.Title,
            ["lifecycle"] = t.Lifecycle.ToString(),
            ["hasWebView"] = t.WebView.LiveCore() != null,
            ["active"] = t.IsActive,
            ["pinned"] = t.IsPinned,
            ["group"] = t.Group?.Name,
            ["loading"] = t.IsLoading,
            ["audio"] = t.IsPlayingAudio,
            ["blocked"] = t.BlockedCount,
            ["blockingPaused"] = t.BlockingPausedForSite,
            ["failureReason"] = t.FailureReason,
        }).ToArray()),
        ["blockingButton"] = BlockingButton.IsVisible ? BlockingButton.ToolTip as string : null,
        ["statusPanel"] = TabStatusPanel.Visibility == System.Windows.Visibility.Visible ? TabStatusTitle.Text + " | " + TabStatusText.Text : null,
        ["orphans"] = new JsonArray(_orphanWebViews.Select(o => (JsonNode)new JsonObject
        {
            ["visibility"] = o.Visibility.ToString(),
            ["isVisible"] = o.IsVisible,
            ["size"] = $"{o.ActualWidth}x{o.ActualHeight}",
            ["inHost"] = WebHost.Children.Contains(o),
            ["handle"] = o.Handle.ToInt64(),
            ["shown"] = ReferenceEquals(o, _shownOrphan),
            ["panelOpen"] = o.LiveCore()?.IsDefaultDownloadDialogOpen,
        }).ToArray()),
        ["activeView"] = _activeTab?.WebView is { } v ? $"{v.Visibility} {v.ActualWidth}x{v.ActualHeight} handle {v.Handle.ToInt64()}" : null,
        ["infoBars"] = new JsonArray(MessageBars.Children.OfType<System.Windows.Controls.Border>().Select(b => (JsonNode)(b.Tag as string ?? string.Empty)).ToArray()),
    };

    private BrowserTab TestTab(JsonObject request) => Tabs[request["tab"]?.GetValue<int>() ?? Tabs.IndexOf(_activeTab!)];

    internal async Task<JsonNode?> TestCommandAsync(string cmd, JsonObject request)
    {
        switch (cmd)
        {
            case "new-tab":
            {
                var tab = CreateTab(request["url"]?.GetValue<string>(), activate: request["activate"]?.GetValue<bool>() ?? true);
                return Tabs.IndexOf(tab);
            }

            case "activate-tab":
                ActivateTab(TestTab(request));
                return true;
            case "navigate":
                NavigateTab(TestTab(request), request["url"]!.GetValue<string>());
                return true;
            case "close-tab":
                return await TestCloseTabAsync(TestTab(request));
            case "unload-tab":
                return await TestUnloadTabAsync(TestTab(request));
            case "sleep-tab":
                return await SleepTabAsync(TestTab(request));
            case "run-policy":
                await ManageBackgroundTabsAsync();
                return true;
            case "unsaved-work":
                return (await DetectUnsavedWorkAsync(TestTab(request))).ToString();
            case "eval":
            {
                var core = TestTab(request).WebView.LiveCore() ?? throw new InvalidOperationException("tab has no live web view");
                var parameters = new JsonObject
                {
                    ["expression"] = request["script"]!.GetValue<string>(),
                    ["awaitPromise"] = true,
                    ["returnByValue"] = true,
                    ["userGesture"] = request["userGesture"]?.GetValue<bool>() ?? false,
                };
                var raw = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", parameters.ToJsonString());
                var reply = JsonNode.Parse(raw)!.AsObject();
                if (reply["exceptionDetails"] is { } error)
                {
                    throw new InvalidOperationException("script error: " + error.ToJsonString());
                }

                return reply["result"]?["value"]?.DeepClone();
            }

            case "cdp":
            {
                var core = TestTab(request).WebView.LiveCore() ?? throw new InvalidOperationException("tab has no live web view");
                var raw = await core.CallDevToolsProtocolMethodAsync(request["method"]!.GetValue<string>(), request["params"]?.ToJsonString() ?? "{}");
                return JsonNode.Parse(raw);
            }

            case "engine":
            {
                var env = Context.EnvironmentOrNull;
                var core = Tabs.Select(t => t.WebView.LiveCore()).FirstOrDefault(c => c != null);
                return new JsonObject
                {
                    ["version"] = env?.BrowserVersionString,
                    ["browserPid"] = core is null ? null : (int)core.BrowserProcessId,
                    ["processes"] = env is null ? null : new JsonArray(env.GetProcessInfos().Select(p => (JsonNode)new JsonObject
                    {
                        ["pid"] = p.ProcessId,
                        ["kind"] = p.Kind.ToString(),
                    }).ToArray()),
                };
            }

            case "process-frames":
            {
                // Which engine process shows which page (to end one page's process from outside, like a crash would).
                var env = Context.EnvironmentOrNull ?? throw new InvalidOperationException("no engine");
                var infos = await env.GetProcessExtendedInfosAsync();
                return new JsonArray(infos.Select(p => (JsonNode)new JsonObject
                {
                    ["pid"] = p.ProcessInfo.ProcessId,
                    ["kind"] = p.ProcessInfo.Kind.ToString(),
                    ["frames"] = new JsonArray(p.AssociatedFrameInfos.Select(f => (JsonNode)(f.Source ?? string.Empty)).ToArray()),
                }).ToArray());
            }

            case "show-infobar":
                ShowInfoBar(request["text"]!.GetValue<string>(), request["action"]?.GetValue<string>(), request["action"] is null ? null : () => { }, warning: true);
                return true;
            case "a11y-audit":
                return await TestAccessibilityAuditAsync(request["invoke"]?.AsArray().Select(n => n!.GetValue<string>()).ToList() ?? new List<string>());
            case "tab-order":
            {
                // Keyboard navigation with Tab (or Shift+Tab) from the address bar, the way FocusManager moves it.
                var backwards = request["backwards"]?.GetValue<bool>() == true;
                AddressBar.Focus();
                var visited = new JsonArray();
                for (var i = 0; i < (request["steps"]?.GetValue<int>() ?? 40); i++)
                {
                    if (System.Windows.Input.Keyboard.FocusedElement is not System.Windows.UIElement current)
                    {
                        break;
                    }

                    current.MoveFocus(new System.Windows.Input.TraversalRequest(backwards
                        ? System.Windows.Input.FocusNavigationDirection.Previous
                        : System.Windows.Input.FocusNavigationDirection.Next));
                    await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);
                    var focused = System.Windows.Input.Keyboard.FocusedElement as System.Windows.FrameworkElement;
                    visited.Add(focused is null ? null : new JsonObject
                    {
                        ["type"] = focused.GetType().Name,
                        ["name"] = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(focused)?.GetName(),
                        ["xname"] = focused.Name,
                        ["focusRing"] = focused is System.Windows.Controls.TextBox || ReferenceEquals(focused.FocusVisualStyle, FindResource("FocusRing")),
                    });
                    if (ReferenceEquals(focused, AddressBar) || focused is Microsoft.Web.WebView2.Wpf.WebView2)
                    {
                        break;
                    }
                }

                return visited;
            }

            case "reload-crashed":
                TabStatusButton_Click(this, new System.Windows.RoutedEventArgs());
                return true;
            case "downloads":
                return new JsonArray(Downloads.Items.Select(i => (JsonNode)new JsonObject
                {
                    ["file"] = i.Record.FilePath,
                    ["name"] = i.FileName,
                    ["url"] = i.Record.Url,
                    ["mime"] = i.Record.MimeType,
                    ["state"] = i.Record.State.ToString(),
                    ["danger"] = i.Record.Danger,
                    ["scan"] = i.Record.ScanStatus.ToString(),
                    ["detail"] = i.Record.ScanDetail,
                    ["held"] = i.IsHeld,
                    ["engineUi"] = i.UsesEngineUi,
                    ["canReview"] = i.CanReview,
                    ["status"] = i.StatusText,
                    ["motw"] = TestReadZoneIdentifier(i.Record.FilePath),
                }).ToArray());
            case "open-download":
            {
                var item = Downloads.Items[request["item"]?.GetValue<int>() ?? 0];
                return TestOpenDownload(item);
            }

            case "filters":
                return new JsonObject
                {
                    ["fullReady"] = Context.Filters.FullEngineReady.IsCompleted,
                    ["networkRules"] = Context.Filters.Engine.NetworkRuleCount,
                    ["updating"] = Context.Filters.IsUpdating,
                    ["lists"] = new JsonArray(Context.Filters.Subscriptions.Select(s => (JsonNode)new JsonObject
                    {
                        ["id"] = s.Id,
                        ["enabled"] = s.Enabled,
                        ["rules"] = s.RuleCount,
                        ["lastError"] = s.LastError,
                        ["lastUpdated"] = s.LastUpdated?.ToString("O"),
                    }).ToArray()),
                };
            case "click-blocking-button": // pressed through its automation interface, like a click
            {
                if (!BlockingButton.IsVisible)
                {
                    throw new InvalidOperationException("the blocking button is not shown");
                }

                var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(BlockingButton);
                ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
                return true;
            }

            case "suggest":
                UpdateSuggestions(request["text"]!.GetValue<string>());
                return true;
            case "cancel-download":
                Downloads.Cancel(Downloads.Items[request["item"]?.GetValue<int>() ?? 0]);
                return true;
            case "review-download":
                return Services.DownloadService.Review(Downloads.Items[request["item"]?.GetValue<int>() ?? 0]);
            case "engine-download-dialog-open":
                return TestTab(request).WebView.LiveCore()!.IsDefaultDownloadDialogOpen;
            case "close-engine-download-dialog":
                TestTab(request).WebView.LiveCore()!.CloseDefaultDownloadDialog();
                return true;
            case "answer-permission":
            {
                var prompt = TestTab(request).PendingPermission ?? throw new InvalidOperationException("no permission prompt");
                prompt.Remember = request["remember"]?.GetValue<bool>() ?? true;
                prompt.Complete(request["allow"]?.GetValue<bool>());
                return prompt.Kind.ToString();
            }

            case "pending-permission":
                return TestTab(request).PendingPermission?.Kind.ToString();
            case "delete-profile":
            {
                var id = request["profile"]!.GetValue<string>();
                var profile = App.Services.Profiles.Profiles.FirstOrDefault(p => p.Id == id) ?? throw new ArgumentException("unknown profile");
                var result = await App.Services.DeleteProfileAsync(profile, this);
                return new JsonObject
                {
                    ["complete"] = result.Complete,
                    ["leftovers"] = new JsonArray(result.Leftovers.Select(l => (JsonNode)l).ToArray()),
                    ["engineError"] = result.EngineError,
                };
            }

            case "update-filters":
                return await App.Services.UpdateFilterListsAsync(request["force"]?.GetValue<bool>() ?? true);
            case "set-theme":
                Settings.Appearance.ThemeId = request["theme"]!.GetValue<string>();
                if (request["tabPosition"]?.GetValue<string>() is { } position)
                {
                    Settings.Appearance.TabPosition = Enum.Parse<Core.Settings.TabPosition>(position);
                }

                Context.SaveSettings();
                return Context.Theme.Id;
            case "tab-look":
                return TestTabLook();
            case "strip": // what the visible tab strip really shows, and how wide
            {
                UpdateLayout();
                var strip = TabStripArea.IsVisible ? (System.Windows.Controls.ItemsControl)TabStrip : VerticalTabStrip;
                var items = new JsonArray();
                foreach (var item in strip.Items)
                {
                    var container = (System.Windows.FrameworkElement)strip.ItemContainerGenerator.ContainerFromItem(item);
                    var texts = Infrastructure.A11y.Descendants(container).OfType<System.Windows.Controls.TextBlock>().Where(t => t.IsVisible && t.Text.Length > 0);
                    items.Add(new JsonObject
                    {
                        ["kind"] = item is TabGroup ? "group" : "tab",
                        ["text"] = string.Join("|", texts.Where(t => t.Name != "Fallback" && t.Text.Any(c => c < 0xE000)).Select(t => t.Text)),
                        ["name"] = item.ToString(),
                        ["line"] = Infrastructure.A11y.Descendants(container).OfType<System.Windows.Shapes.Rectangle>().FirstOrDefault(r => r.Name == "GroupLine" && r.IsVisible)?.Fill?.ToString(),
                        ["width"] = container.ActualWidth,
                    });
                }

                return new JsonObject
                {
                    ["strip"] = strip.Name,
                    ["items"] = items,
                    ["panelWidth"] = VerticalTabsPanel.IsVisible ? VerticalTabsPanel.ActualWidth : 0,
                };
            }

            case "group":
            {
                var tab = TestTab(request);
                var group = request["group"]?.GetValue<string>() is { } wanted ? Groups.FirstOrDefault(g => g.Name == wanted) : null;
                switch (request["op"]!.GetValue<string>())
                {
                    case "new":
                        AddToNewGroup(tab, request["name"]!.GetValue<string>());
                        break;
                    case "add":
                        AddToGroup(tab, group!);
                        break;
                    case "remove":
                        RemoveFromGroup(tab);
                        break;
                    case "ungroup":
                        Ungroup(group!);
                        break;
                    case "new-tab":
                        NewTabInGroup(group!);
                        break;
                    case "click": // the label, through its automation interface
                    {
                        UpdateLayout();
                        var strip = TabStripArea.IsVisible ? (System.Windows.Controls.ItemsControl)TabStrip : VerticalTabStrip;
                        var button = Infrastructure.A11y.Descendants(strip.ItemContainerGenerator.ContainerFromItem(group)).OfType<System.Windows.Controls.Button>().First();
                        ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(button)
                            .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
                        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle); // the click arrives as an event
                        break;
                    }

                    case "drop-tab":
                        DropTabOn(tab, Tabs[request["target"]!.GetValue<int>()]);
                        break;
                    case "drop-group":
                        MoveGroup(group!, Tabs[request["target"]!.GetValue<int>()]);
                        break;
                    case "move":
                        MoveActiveTab(request["delta"]!.GetValue<int>());
                        break;
                    case "cycle":
                        CycleTab(request["delta"]!.GetValue<int>());
                        break;
                    case "reopen":
                        ReopenClosedTab();
                        break;
                }

                return true;
            }

            case "vertical-tabs":
                if (request["compact"] is not null)
                {
                    VerticalTabsToggle_Click(this, new System.Windows.RoutedEventArgs());
                }
                else
                {
                    ToggleVerticalTabs();
                }

                return true;
            case "update-check":
                return await App.Services.Updates.CheckAsync();
            case "update-state":
                return new JsonObject
                {
                    ["pid"] = Environment.ProcessId,
                    ["phase"] = App.Services.Updates.Phase.ToString(),
                    ["status"] = App.Services.Updates.Status,
                    ["buildNumber"] = Services.UpdateService.BuildNumber,
                    ["previous"] = App.Services.Updates.Files.PreviousBuild()?.Info.BuildNumber,
                    ["previousHasData"] = App.Services.Updates.Files.PreviousBuild()?.HasData,
                    ["confirmed"] = App.Services.Updates.Files.ReadInstalled().Confirmed,
                };
            case "update-restart":
                _ = App.Services.Updates.RestartAsync(this);
                return true;
            case "update-go-back":
                _ = App.Services.Updates.GoBackAsync(this, request["data"]?.GetValue<bool>() == true);
                return true;
            case "open-settings":
                OpenSettings(request["section"]?.GetValue<string>());
                return true;
            case "open-theme-editor":
                // The editor is modal; open it after replying so the test channel is not blocked.
                _ = Dispatcher.BeginInvoke(() => ThemeEditorWindow.Show(this, Context.Theme));
                return true;
            default:
                throw new ArgumentException("unknown command " + cmd);
        }
    }

    /// <summary>How the active tab is drawn (in whichever tab strip is visible) and what the frame is painted with.</summary>
    private JsonObject TestTabLook()
    {
        UpdateLayout();
        var strip = TabStripArea.IsVisible ? (System.Windows.Controls.ItemsControl)TabStrip : VerticalTabStrip;
        var container = strip.ItemContainerGenerator.ContainerFromItem(_activeTab) as System.Windows.DependencyObject
            ?? throw new InvalidOperationException("active tab has no container");
        var root = Infrastructure.A11y.Descendants(container).OfType<System.Windows.Controls.Border>().First(b => b.Name == "TabRoot");
        var title = Infrastructure.A11y.Descendants(root).OfType<System.Windows.Controls.TextBlock>().First(t => t.Name == "TitleText");
        static string? Color(System.Windows.Media.Brush? brush) => (brush as System.Windows.Media.SolidColorBrush)?.Color.ToString();
        return new JsonObject
        {
            ["strip"] = strip.Name,
            ["background"] = Color(root.Background),
            ["borderBrush"] = Color(root.BorderBrush),
            ["border"] = root.BorderThickness.ToString(),
            ["glow"] = (root.Effect as System.Windows.Media.Effects.DropShadowEffect)?.Color.ToString(),
            ["title"] = Color(title.Foreground),
            ["frame"] = TitleBar.Background switch
            {
                System.Windows.Media.LinearGradientBrush g => "gradient " + string.Join(" ", g.GradientStops.Select(s => s.Color.ToString())),
                var b => Color(b),
            },
        };
    }

    /// <summary>
    /// What a screen reader gets for every visible control of the window and of the pop-ups opened by the named
    /// buttons (pressed through their automation interface, like assistive technology would): its name, whether
    /// Tab reaches it, and whether keyboard focus is drawn visibly.
    /// </summary>
    private async Task<JsonArray> TestAccessibilityAuditAsync(List<string> invoke)
    {
        var result = new JsonArray();
        var ring = FindResource("FocusRing");
        void Audit(System.Windows.DependencyObject root, string where)
        {
            foreach (var node in Infrastructure.A11y.Descendants(root))
            {
                if (node is not System.Windows.FrameworkElement { IsVisible: true } fe
                    || fe is not (System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.TextBox or System.Windows.Controls.ComboBox
                        or System.Windows.Controls.ListBoxItem or System.Windows.Controls.Slider or System.Windows.Controls.MenuItem))
                {
                    continue;
                }

                if (fe.TemplatedParent is System.Windows.Controls.ComboBox)
                {
                    continue; // the drop-down part of a combo box (the combo box itself is checked)
                }

                var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(fe);
                result.Add(new JsonObject
                {
                    ["where"] = where,
                    ["type"] = fe.GetType().Name,
                    ["name"] = peer?.GetName(),
                    ["xname"] = fe.Name,
                    ["tooltip"] = fe.ToolTip as string,
                    ["tabStop"] = fe.Focusable && System.Windows.Input.KeyboardNavigation.GetIsTabStop(fe),
                    ["focusRing"] = fe is System.Windows.Controls.TextBox || ReferenceEquals(fe.FocusVisualStyle, ring),
                });
            }
        }

        Audit(this, "window");

        // Items of lists that are not ListBoxes (the tab strips) are announced by the text of their data item.
        foreach (var items in new System.Windows.Controls.ItemsControl[] { TabStrip, VerticalTabStrip, BookmarkBarItems, SidebarList })
        {
            if (!items.IsVisible || System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(items) is not { } listPeer)
            {
                continue;
            }

            foreach (var child in listPeer.GetChildren() ?? new List<System.Windows.Automation.Peers.AutomationPeer>())
            {
                result.Add(new JsonObject
                {
                    ["where"] = "list:" + items.Name,
                    ["type"] = "Item",
                    ["name"] = child.GetName(),
                    ["xname"] = items.Name,
                    ["tabStop"] = false,
                    ["focusRing"] = false,
                });
            }
        }

        foreach (var name in invoke)
        {
            if (FindName(name) is not System.Windows.Controls.Button button)
            {
                throw new ArgumentException("no button " + name);
            }

            var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
            ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
            await Task.Delay(400);
            foreach (var popup in new[] { SiteInfoPopup, ShieldPopup, BookmarkPopup, DownloadsPopup, ProfilePopup }.Where(p => p.IsOpen && p.Child != null))
            {
                Audit(popup.Child, name);
                popup.IsOpen = false;
            }
        }

        return result;
    }

    /// <summary>
    /// The file's Mark of the Web. The engine and Microsoft Defender may still be writing or scanning it, so it is
    /// read with full sharing and a few short retries ("(busy)" if it stays locked).
    /// </summary>
    private static string? TestReadZoneIdentifier(string path)
    {
        var stream = path + ":Zone.Identifier";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!File.Exists(path) || !File.Exists(stream))
                {
                    return null;
                }

                using var s = new FileStream(stream, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return new StreamReader(s).ReadToEnd();
            }
            catch (IOException)
            {
                Thread.Sleep(100);
            }
        }

        return "(busy)";
    }

    /// <summary>The path a user's "close tab" click takes.</summary>
    private Task<bool> TestCloseTabAsync(BrowserTab tab) => RequestCloseTabsAsync([tab]);

    /// <summary>The path the "Unload (free memory)" menu item takes.</summary>
    private Task<bool> TestUnloadTabAsync(BrowserTab tab) => RequestUnloadTabAsync(tab);

    private bool TestOpenDownload(Services.DownloadItem item) => Downloads.Open(item, this);
}
#endif
