using System.Windows;
using System.Windows.Controls;

namespace DoubleShoter.Views
{
    public partial class MainWindow : Window
    {
        // Consolidated Single-WebView Player Environment
        private Microsoft.Web.WebView2.Core.CoreWebView2Environment? _sharedEnvironment;

        // ── Preview WebView2 state (for display in the panel) ─────────────
        private bool _previewInitialized = false;
        private volatile bool _isClosing = false;
        private readonly System.Threading.SemaphoreSlim _previewInitLock = new(1, 1);
        private System.Windows.Threading.DispatcherTimer? _titleTimer;

        // ── Global USB/2D/Bluetooth Barcode Scanner Listener (Dual-Channel + Arabic-layout + No-Enter safe!) ──
        private readonly Helpers.DualChannelBarcodeScanner _barcodeScanner = new(maxInterKeyMs: 95, dedupCooldownMs: 650);
        private readonly System.Diagnostics.Stopwatch _scannerClock = System.Diagnostics.Stopwatch.StartNew();
        private readonly System.Windows.Threading.DispatcherTimer _scannerIdleTimer;

        public MainWindow()
        {
            InitializeComponent();
            _scannerIdleTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = System.TimeSpan.FromMilliseconds(180)
            };
            _scannerIdleTimer.Tick += ScannerIdleTimer_Tick;

            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
            PreviewKeyDown += MainWindow_PreviewKeyDown;
            PreviewTextInput += MainWindow_PreviewTextInput;
            _barcodeScanner.BarcodeScanned += OnGlobalBarcodeScanned;
        }

        private void OnGlobalBarcodeScanned(string cardCode)
        {
            _scannerIdleTimer.Stop();

            // Strip any accidental raw barcode burst typed into a focused TextBox (e.g. POS product search)
            if (System.Windows.Input.Keyboard.FocusedElement is TextBox focusedTextBox)
            {
                string cleaned = Helpers.DualChannelBarcodeScanner.StripScannedSuffix(focusedTextBox.Text, cardCode);
                if (!string.Equals(cleaned, focusedTextBox.Text, System.StringComparison.Ordinal))
                {
                    focusedTextBox.Text = cleaned;
                    focusedTextBox.CaretIndex = cleaned.Length;
                }
            }

            // On Login screen, suppress routing & clear any accidental barcode burst in PasswordBox
            if (DataContext is not ViewModels.MainViewModel vm || !vm.IsLoggedIn)
            {
                if (System.Windows.Input.Keyboard.FocusedElement is PasswordBox focusedPwd)
                {
                    focusedPwd.Clear();
                }
                return;
            }

            vm.HandleGlobalBarcodeScanned(cardCode);
        }

        private void ScannerIdleTimer_Tick(object? sender, System.EventArgs e)
        {
            _scannerIdleTimer.Stop();
            if (DataContext is not ViewModels.MainViewModel vm || !vm.IsLoggedIn)
            {
                _barcodeScanner.Reset();
                return;
            }

            _barcodeScanner.TryFlushIdle(_scannerClock.ElapsedMilliseconds);
        }

        private void ArmScannerIdleTimer()
        {
            _scannerIdleTimer.Stop();
            if (_barcodeScanner.HasPendingInput)
            {
                _scannerIdleTimer.Interval = _barcodeScanner.HasCompleteExplicitCardCode
                    ? System.TimeSpan.FromMilliseconds(55)
                    : System.TimeSpan.FromMilliseconds(180);
                _scannerIdleTimer.Start();
            }
        }

        private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (DataContext is not ViewModels.MainViewModel vm) return;

            long nowMs = _scannerClock.ElapsedMilliseconds;
            var actualKey = Helpers.BarcodeScannerBuffer.ResolveActualKey(e);
            if (_barcodeScanner.FeedKeyDown(actualKey, System.Windows.Input.Keyboard.Modifiers, nowMs))
            {
                _scannerIdleTimer.Stop();
                if (vm.IsLoggedIn)
                {
                    e.Handled = true;
                }
                return;
            }

            if (vm.IsLoggedIn)
            {
                ArmScannerIdleTimer();
            }
        }

        private void MainWindow_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
        {
            if (DataContext is not ViewModels.MainViewModel vm) return;
            if (string.IsNullOrEmpty(e.Text)) return;

            long nowMs = _scannerClock.ElapsedMilliseconds;
            if (_barcodeScanner.FeedTextInput(e.Text, nowMs))
            {
                _scannerIdleTimer.Stop();
                if (vm.IsLoggedIn)
                {
                    e.Handled = true;
                }
                return;
            }

            if (vm.IsLoggedIn)
            {
                ArmScannerIdleTimer();
            }
        }

        // ══════════════════════════════════════════════════════════════════
        // STARTUP / SHUTDOWN
        // ══════════════════════════════════════════════════════════════════

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            // 1. Prepare title polling timer (starts lazily only when YouTube panel/mini-player is open)
            _titleTimer = new System.Windows.Threading.DispatcherTimer();
            _titleTimer.Interval = System.TimeSpan.FromSeconds(2);
            _titleTimer.Tick += TitleTimer_Tick;

            // 2. Register to VM property changed for lazy loading WebView2
            if (DataContext is ViewModels.MainViewModel vm)
            {
                vm.PropertyChanged += Vm_PropertyChanged;

                // 3. Automatic OTA update check shortly after window finishes rendering (including first-time install!)
                try
                {
                    await System.Threading.Tasks.Task.Delay(1200);
                    if (IsLoaded)
                    {
                        await vm.CheckForUpdatesOnStartupAsync(this);
                    }
                }
                catch { }
            }
        }

        private async void Vm_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "IsYoutubeVisible" || e.PropertyName == "IsYoutubeMiniVisible")
            {
                if (DataContext is ViewModels.MainViewModel vm)
                {
                    bool anyYoutubeOpen = vm.IsYoutubeVisible || vm.IsYoutubeMiniVisible;
                    if (anyYoutubeOpen)
                    {
                        _titleTimer?.Start();
                        await InitializePreviewAsync();
                    }
                    else
                    {
                        _titleTimer?.Stop();
                    }
                }
            }
        }

        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            _isClosing = true;
            try
            {
                _scannerIdleTimer.Stop();
                _scannerIdleTimer.Tick -= ScannerIdleTimer_Tick;

                if (_titleTimer != null)
                {
                    _titleTimer.Stop();
                    _titleTimer.Tick -= TitleTimer_Tick;
                    _titleTimer = null;
                }

                if (DataContext is ViewModels.MainViewModel vm)
                {
                    vm.PropertyChanged -= Vm_PropertyChanged;
                    vm.Cleanup();
                }

                YoutubePreviewWebView?.Dispose();
                _previewInitLock.Dispose();
            }
            catch { }
        }

        // ══════════════════════════════════════════════════════════════════
        // PREVIEW WEBVIEW2 (muted, display only)
        // ══════════════════════════════════════════════════════════════════

        private async System.Threading.Tasks.Task InitializePreviewAsync()
        {
            if (_previewInitialized || _isClosing) return;

            bool acquired = false;
            try
            {
                await _previewInitLock.WaitAsync();
                acquired = true;
            }
            catch (System.ObjectDisposedException)
            {
                return;
            }

            try
            {
                if (_previewInitialized || _isClosing) return;

                string cacheFolder = System.IO.Path.Combine(
                    DoubleShoter.Helpers.AppPaths.AppDataFolder, "WebView2Cache");
                System.IO.Directory.CreateDirectory(cacheFolder);

                // Performance optimizations for low-spec cashier environments
                var options = new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions(
                    additionalBrowserArguments: "--autoplay-policy=no-user-gesture-required " +
                                                 "--disable-background-timer-throttling " +
                                                 "--disable-backgrounding-occluded-windows " +
                                                 "--disable-renderer-backgrounding " +
                                                 "--disable-features=CalculateWindowOcclusion " +
                                                 "--disable-gpu-program-cache " +
                                                 "--disable-gpu-shader-disk-cache " +
                                                 "--disable-smooth-scrolling");

                _sharedEnvironment = await Microsoft.Web.WebView2.Core.CoreWebView2Environment
                                        .CreateAsync(null, cacheFolder, options);

                await YoutubePreviewWebView.EnsureCoreWebView2Async(_sharedEnvironment);

                // Mobile UA
                YoutubePreviewWebView.CoreWebView2.Settings.UserAgent =
                    "Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 " +
                    "(KHTML, like Gecko) Chrome/114.0.0.0 Mobile Safari/537.36";
                YoutubePreviewWebView.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false;
                YoutubePreviewWebView.CoreWebView2.Settings.IsGeneralAutofillEnabled  = false;

                // Inject script to override Page Visibility API on document creation to keep audio playing in background/minimized state
                await YoutubePreviewWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(@"
                    (function() {
                        try {
                            Object.defineProperty(document, 'hidden', { get: function() { return false; } });
                            Object.defineProperty(document, 'visibilityState', { get: function() { return 'visible'; } });
                            Object.defineProperty(document, 'webkitHidden', { get: function() { return false; } });
                            Object.defineProperty(document, 'webkitVisibilityState', { get: function() { return 'visible'; } });
                        } catch (e) {}

                        document.addEventListener('visibilitychange', function(e) {
                            e.stopImmediatePropagation();
                        }, true);
                        document.addEventListener('webkitvisibilitychange', function(e) {
                            e.stopImmediatePropagation();
                        }, true);
                    })();
                ");

                // After each page load: inject ad blocker and autoplay adjustments
                YoutubePreviewWebView.CoreWebView2.NavigationCompleted += async (s, ev) =>
                {
                    await InjectPreviewScriptAsync();
                };

                // Handle WebView2 crashes safely: RenderProcessExited can reload, BrowserProcessExited requires re-init
                YoutubePreviewWebView.CoreWebView2.ProcessFailed += (s, ev) =>
                {
                    System.Diagnostics.Debug.WriteLine($"WebView2 process failed: {ev.ProcessFailedKind}, reason: {ev.Reason}");
                    if (ev.ProcessFailedKind == Microsoft.Web.WebView2.Core.CoreWebView2ProcessFailedKind.BrowserProcessExited)
                    {
                        _previewInitialized = false;
                        Dispatcher.BeginInvoke(() =>
                        {
                            WebViewErrorCard.Visibility = Visibility.Visible;
                            TxtWebViewErrorDetails.Text = "توقف مشغل WebView2 بشكل مفاجئ. اضغط إعادة المحاولة.";
                            TxtWebViewErrorDetails.Visibility = Visibility.Visible;
                        });
                    }
                    else if (ev.ProcessFailedKind == Microsoft.Web.WebView2.Core.CoreWebView2ProcessFailedKind.RenderProcessExited)
                    {
                        try
                        {
                            YoutubePreviewWebView.Reload();
                        }
                        catch { }
                    }
                };

                YoutubePreviewWebView.Source = new System.Uri("https://m.youtube.com");

                _previewInitialized = true;
                WebViewErrorCard.Visibility = Visibility.Collapsed;
            }
            catch (System.Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Preview init failed: {ex.Message}");
                WebViewErrorCard.Visibility = Visibility.Visible;
                TxtWebViewErrorDetails.Text       = $"تفاصيل: {ex.Message}";
                TxtWebViewErrorDetails.Visibility = Visibility.Visible;
            }
            finally
            {
                if (acquired && !_isClosing)
                {
                    try { _previewInitLock.Release(); } catch (System.ObjectDisposedException) { } catch { }
                }
            }
        }

        private async System.Threading.Tasks.Task InjectPreviewScriptAsync()
        {
            try
            {
                if (YoutubePreviewWebView.CoreWebView2 == null) return;
                await YoutubePreviewWebView.ExecuteScriptAsync(@"
                    (function() {
                        if (window.__romaPreviewInjected) return;
                        window.__romaPreviewInjected = true;

                        // ── Ad Blocker ──────────────────────────────────────────
                        var s = document.createElement('style');
                        s.innerHTML = `
                            .ad-container, #masthead-ad, .video-ads,
                            .ytp-ad-progress-list, .ytp-ad-overlay-container,
                            .ytp-ad-message-container, .player-ads,
                            ytd-promoted-sparkles-web-renderer,
                            ytd-display-ad-renderer,
                            .ad-showing, .ad-interrupting { display:none!important }
                        `;
                        (document.head || document.documentElement).appendChild(s);

                        // Unmute all videos (this is the single main audio source now)
                        function unmuteAll() {
                            document.querySelectorAll('video').forEach(function(v) {
                                v.muted = false;
                            });
                        }
                        unmuteAll();
                        new MutationObserver(unmuteAll).observe(document.body || document,
                            { childList: true, subtree: true });

                        // ── Skip ads ────────────────────────────────────────────
                        setInterval(function() {
                            var skip = document.querySelector(
                                '.ytp-ad-skip-button,.ytp-ad-skip-button-modern,.ytp-skip-ad-button');
                            if (skip) skip.click();
                        }, 500);
                    })();
                ");
            }
            catch { /* fail silently */ }
        }

        // Audio synchronization event handler removed (obsolete under single WebView design)

        // ══════════════════════════════════════════════════════════════════
        // PRESET BUTTONS
        // ══════════════════════════════════════════════════════════════════

        private void BtnPreset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string url)
            {
                try
                {
                    var uri = new System.Uri(url);
                    // Navigate directly on our single active player
                    if (_previewInitialized && YoutubePreviewWebView.CoreWebView2 != null)
                        YoutubePreviewWebView.Source = uri;
                }
                catch (System.Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Preset navigate failed: {ex.Message}");
                }
            }
        }

        // ══════════════════════════════════════════════════════════════════
        // ERROR BUTTONS
        // ══════════════════════════════════════════════════════════════════

        private async void BtnRetryWebView_Click(object sender, RoutedEventArgs e)
        {
            _previewInitialized                 = false;
            WebViewErrorCard.Visibility = Visibility.Collapsed;
            await InitializePreviewAsync();
        }

        private void BtnInstallWebView_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Safely open the official Microsoft Edge WebView2 download page instead of executing an unverified binary from %TEMP%
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "https://developer.microsoft.com/en-us/microsoft-edge/webview2/#download-section",
                    UseShellExecute = true
                });
                System.Windows.MessageBox.Show(
                    "تم فتح الصفحة الرسمية لمايكروسوفت لتحميل Microsoft Edge WebView2 Runtime.\nبعد التثبيت اضغط على زر (إعادة المحاولة).",
                    "تثبيت WebView2",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information,
                    MessageBoxResult.OK,
                    MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
            catch (System.Exception ex)
            {
                System.Windows.MessageBox.Show(
                    $"تعذر فتح صفحة التحميل:\n{ex.Message}",
                    "خطأ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        // ══════════════════════════════════════════════════════════════════
        // WINDOW CHROME BUTTONS
        // ══════════════════════════════════════════════════════════════════

        private void BtnMinimize_Click(object sender, RoutedEventArgs e)
            => WindowState = WindowState.Minimized;

        private void BtnMaximize_Click(object sender, RoutedEventArgs e)
            => WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;

        private void BtnClose_Click(object sender, RoutedEventArgs e)
            => Close();

        // ══════════════════════════════════════════════════════════════════
        // YOUTUBE MINI PLAYER CONTROLS & API
        // ══════════════════════════════════════════════════════════════════

        public async System.Threading.Tasks.Task<string> GetTitleAsync()
        {
            if (!_previewInitialized || YoutubePreviewWebView.CoreWebView2 == null) return "لا توجد أغنية";
            try
            {
                string rawTitle = await YoutubePreviewWebView.ExecuteScriptAsync("document.title");
                if (string.IsNullOrEmpty(rawTitle) || rawTitle == "null") return "لا توجد أغنية";
                
                string title = System.Text.Json.JsonSerializer.Deserialize<string>(rawTitle) ?? "";
                if (title.EndsWith(" - YouTube"))
                {
                    title = title.Substring(0, title.Length - 10);
                }
                return string.IsNullOrEmpty(title) || title == "YouTube" ? "لا توجد أغنية" : title;
            }
            catch
            {
                return "لا توجد أغنية";
            }
        }

        public async System.Threading.Tasks.Task TogglePlayPauseAsync()
        {
            if (!_previewInitialized || YoutubePreviewWebView.CoreWebView2 == null) return;
            try
            {
                await YoutubePreviewWebView.ExecuteScriptAsync(@"
                    (function() {
                        var v = document.querySelector('video');
                        if (v) {
                            if (v.paused) v.play(); else v.pause();
                        }
                    })();
                ");
            }
            catch (System.Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"PlayPause failed: {ex.Message}");
            }
        }

        public async System.Threading.Tasks.Task NextTrackAsync()
        {
            if (!_previewInitialized || YoutubePreviewWebView.CoreWebView2 == null) return;
            try
            {
                await YoutubePreviewWebView.ExecuteScriptAsync(@"
                    (function() {
                        var nextBtn = document.querySelector('.ytp-next-button') || document.querySelector('button[aria-label=""Next video""]') || document.querySelector('button[aria-label=""Next""]') || document.querySelector('.next-button');
                        if (nextBtn) {
                            nextBtn.click();
                        } else {
                            var firstNext = document.querySelector('a.compact-media-item-image') || document.querySelector('ytd-compact-video-renderer a');
                            if (firstNext) firstNext.click();
                        }
                    })();
                ");
            }
            catch (System.Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Next track failed: {ex.Message}");
            }
        }

        public async System.Threading.Tasks.Task PrevTrackAsync()
        {
            if (!_previewInitialized || YoutubePreviewWebView.CoreWebView2 == null) return;
            try
            {
                await YoutubePreviewWebView.ExecuteScriptAsync(@"
                    (function() {
                        var prevBtn = document.querySelector('.ytp-prev-button') || document.querySelector('button[aria-label=""Previous""]') || document.querySelector('.prev-button');
                        if (prevBtn) {
                            prevBtn.click();
                        } else {
                            window.history.back();
                        }
                    })();
                ");
            }
            catch (System.Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Prev track failed: {ex.Message}");
            }
        }

        private async void TitleTimer_Tick(object? sender, System.EventArgs e)
        {
            if (_previewInitialized && YoutubePreviewWebView.CoreWebView2 != null)
            {
                string title = await GetTitleAsync();
                TxtMiniPlayerTitle.Text = title;
            }
        }

        private async void BtnMiniPlayPause_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            await TogglePlayPauseAsync();
        }

        private async void BtnMiniNext_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            await NextTrackAsync();
        }

        private async void BtnMiniPrev_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            await PrevTrackAsync();
        }

        private void BtnMiniMaximize_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (DataContext is ViewModels.MainViewModel vm)
            {
                vm.IsYoutubeVisible = true;
                vm.IsYoutubeMiniVisible = false;
            }
        }

        private void BtnMinimizePlayer_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (DataContext is ViewModels.MainViewModel vm)
            {
                vm.IsYoutubeVisible = false;
                vm.IsYoutubeMiniVisible = true;
            }
        }
    }
}
