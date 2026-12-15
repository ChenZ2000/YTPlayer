using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MessageBox = YTPlayer.MessageBox;
using Microsoft.Web.WebView2.Core;
using YTPlayer.Core.Auth;
using YTPlayer.Core;
using YTPlayer.Models;
using YTPlayer.Models.Auth;
using YTPlayer.Utils;
using QRCoder;

namespace YTPlayer.Forms
{
    /// <summary>
    /// 登录窗体 - 支持二维码、短信验证码和网页登录
    /// </summary>
    public partial class LoginForm : Form
    {
        private readonly NeteaseApiClient _apiClient;
        private CancellationTokenSource? _qrCheckCancellation;
        private QrLoginSession? _qrSession;
        private bool _riskLinkPromptShown;
        private bool _webLoginInitialized;
        private bool _webLoginProcessing;
        private bool _webLoginCompleted;
        private bool _webPreheated;
        private bool _webPreheatInProgress;
        private bool _webReloadedAfterFailure;
        private bool _webAutoLoginClicked;
        private bool _webAutoLoginRequested;
        private bool _webRuntimeInstallAttempted;
        private string? _webUserDataFolder;
        private CoreWebView2Environment? _webEnvironment;
        private const string WebLoginUrl = "https://music.163.com";
        private const string WebPreheatUrl = "https://music.163.com/favicon.ico";
        private const string WebView2DownloadUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";
        private readonly string[] _webCookieDomains =
        {
            "https://music.163.com",
            "https://interface.music.163.com",
            "https://login.music.163.com",
            "https://passport.music.163.com",
            "https://163.com"
        };

        /// <summary>
        /// 登录成功事件
        /// </summary>
        public event EventHandler<LoginSuccessEventArgs> LoginSuccess = delegate { };

        public LoginForm(NeteaseApiClient apiClient)
        {
            // ⭐ Layer 3 防护：确保 API 客户端不为 null
            if (apiClient == null)
            {
                throw new ArgumentNullException(nameof(apiClient),
                    L.T("Sign-in requires a valid API client."));
            }

            _apiClient = apiClient;
            InitializeComponent();
            InitializeInteractiveLogin();
            ThemeManager.ApplyTheme(this);
            InitializeCustomComponents();
        }

        private void InitializeCustomComponents()
        {
            // 设置窗体属性
            this.Text = L.T("Sign in to YTPlayer");
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.KeyPreview = true;

            // 默认显示二维码登录标签页
            loginTabControl.SelectedIndex = 0;

            // 绑定事件
            this.Load += LoginForm_Load;
            this.FormClosing += LoginForm_FormClosing;
            loginTabControl.SelectedIndexChanged += LoginTabControl_SelectedIndexChanged;
            this.SizeChanged += (_, _) =>
            {
                UpdateQrLayout();
                UpdateWebLayout();
            };
            // The tab pages finish laying out after the form's SizeChanged event.
            qrTabPage.ClientSizeChanged += (_, _) => UpdateQrLayout();
            qrStatusLabel.TextChanged += (_, _) => UpdateQrLayout();
            webTopPanel.ClientSizeChanged += (_, _) => UpdateWebLayout();

            UpdateQrLayout();
            UpdateWebLayout();
        }

        private void LoginForm_Load(object? sender, EventArgs e)
        {
            UpdateQrLayout();
            UpdateWebLayout();

            // 如果默认显示二维码标签页，则加载二维码
            if (loginTabControl.SelectedIndex == 0)
            {
                LoadQrCodeAsync().SafeFireAndForget("Login QR load");
            }
        }

        private void LoginForm_FormClosing(object? sender, FormClosingEventArgs e)
        {
            System.Diagnostics.Debug.WriteLine($"[LoginForm] ========== 窗口正在关闭 ==========");
            System.Diagnostics.Debug.WriteLine($"[LoginForm] DialogResult={this.DialogResult}");
            System.Diagnostics.Debug.WriteLine($"[LoginForm] CloseReason={e.CloseReason}");

            CancelInteractiveOperation();
            _smsTimer.Stop();
            // 取消二维码检查任务
            if (_qrCheckCancellation != null && !_qrCheckCancellation.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine($"[LoginForm] 取消轮询任务");
                _qrCheckCancellation.Cancel();
            }
            System.Diagnostics.Debug.WriteLine($"[LoginForm] ========== 窗口关闭处理完成 ==========");

            // The per-window InPrivate profile is removed after its browser process exits.
        }

        private void LoginTabControl_SelectedIndexChanged(object? sender, EventArgs e)
        {
            CancelInteractiveOperation();
            ResetWeChatView();
            // 切换到二维码登录
            if (loginTabControl.SelectedTab == qrTabPage)
            {
                UpdateQrLayout();
                LoadQrCodeAsync().SafeFireAndForget("Login QR load");
            }
            else
            {
                // 切换到短信登录，取消二维码检查
                _qrCheckCancellation?.Cancel();

                // 打开网页登录时启动 WebView
                if (loginTabControl.SelectedTab == webTabPage)
                {
                    UpdateWebLayout();
                    _ = InitializeWebLoginAsync();
                }
            }
        }

        #region 二维码登录

        private async Task LoadQrCodeAsync()
        {
            System.Diagnostics.Debug.WriteLine($"[LoginForm] ========== LoadQrCodeAsync开始 ==========");
            _qrCheckCancellation?.Cancel();
            _qrCheckCancellation?.Dispose();
            _qrCheckCancellation = new CancellationTokenSource();
            var cancellationToken = _qrCheckCancellation.Token;
            try
            {
                _riskLinkPromptShown = false;

                // 显示加载状态
                SetQrImage(null);
                qrStatusLabel.Text = L.T("Loading QR code…");
                qrStatusLabel.ForeColor = GetStatusTextColor(muted: true);
                refreshQrButton.Enabled = false;

                System.Diagnostics.Debug.WriteLine("[LoginForm] 调用_apiClient.CreateQrLoginSessionAsync()...");
                var session = await _apiClient.CreateQrLoginSessionAsync();
                if (cancellationToken.IsCancellationRequested || IsDisposed || Disposing) return;
                _qrSession = session;
                if (_qrSession == null || string.IsNullOrEmpty(_qrSession.Key))
                {
                    qrStatusLabel.Text = L.T("Could not retrieve the QR code. Refresh to try again.");
                    qrStatusLabel.ForeColor = GetStatusTextColor();
                    refreshQrButton.Enabled = true;
                    return;
                }

                string qrUrl = _qrSession.Url ?? throw new InvalidOperationException(L.T("QR session URL is missing."));
                string qrKey = _qrSession.Key ?? throw new InvalidOperationException(L.T("QR session key is missing."));

                // 生成二维码图片（像素级渲染，避免缩放插值导致扫码失败）
                Bitmap qrImage = CreateQrBitmap(qrUrl, qrPictureBox.Width, qrPictureBox.Height);
                SetQrImage(qrImage);

                qrStatusLabel.Text = L.T("Scan with the NetEase Cloud Music app to sign in.");
                qrStatusLabel.ForeColor = GetStatusTextColor();
                refreshQrButton.Enabled = true;

                // 开始轮询检查二维码状态
                System.Diagnostics.Debug.WriteLine($"[LoginForm] 开始轮询检查二维码状态...");
                await CheckQrCodeStatusAsync(qrKey, cancellationToken);
            }
            catch (Exception ex)
            {
                if (cancellationToken.IsCancellationRequested || IsDisposed || Disposing) return;
                System.Diagnostics.Debug.WriteLine($"[LoginForm] LoadQrCodeAsync异常: {ex.Message}");
                qrStatusLabel.Text = L.F($"Loading failed. {ex.Message}");
                qrStatusLabel.ForeColor = GetStatusTextColor();
                refreshQrButton.Enabled = true;
            }
        }

        private async Task CheckQrCodeStatusAsync(string qrKey, CancellationToken cancellationToken)
        {
            System.Diagnostics.Debug.WriteLine($"[LoginForm] CheckQrCodeStatusAsync开始，qrKey={qrKey}");
            int pollCount = 0;
            int delayMs = 2000; // 初始延迟2秒
            bool userScanned = false;
            int consecutiveErrors = 0;
            const int maxConsecutiveErrors = 5;

            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    pollCount++;
                    System.Diagnostics.Debug.WriteLine($"[LoginForm] 轮询#{pollCount}，等待{delayMs}ms...");
                    await Task.Delay(delayMs, cancellationToken);

                    System.Diagnostics.Debug.WriteLine($"[LoginForm] 轮询#{pollCount}，调用PollQrLoginAsync...");

                    QrLoginPollResult result;
                    try
                    {
                        result = await _apiClient.PollQrLoginAsync(qrKey, cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception pollEx)
                    {
                        System.Diagnostics.Debug.WriteLine($"[LoginForm] ⚠️ 轮询#{pollCount}异常: {pollEx.Message}");
                        consecutiveErrors++;
                        if (consecutiveErrors >= maxConsecutiveErrors)
                        {
                            qrStatusLabel.Text = L.T("Sign-in failed. The server sent an unexpected response. Try again later or sign in by SMS.");
                            qrStatusLabel.ForeColor = GetStatusTextColor();
                            refreshQrButton.Enabled = true;
                            return;
                        }
                        continue;
                    }

                    System.Diagnostics.Debug.WriteLine($"[LoginForm] 轮询#{pollCount}，返回状态={result.State}, 原始Code={result.RawCode}");

                    // 将解析/解压失败（RawCode == -2）视为网络抖动，最多重试 maxConsecutiveErrors 次
                    if (result.State == QrLoginState.Error && result.RawCode == -2)
                    {
                        consecutiveErrors++;
                        if (consecutiveErrors >= maxConsecutiveErrors)
                        {
                            qrStatusLabel.Text = L.T("Sign-in failed. The server sent an unexpected response. Try again later or sign in by SMS.");
                            qrStatusLabel.ForeColor = GetStatusTextColor();
                            refreshQrButton.Enabled = true;
                            return;
                        }

                        continue;
                    }
                    else
                    {
                        consecutiveErrors = 0;
                    }

                    switch (result.State)
                    {
                        case QrLoginState.WaitingForScan:
                            qrStatusLabel.Text = L.T("Waiting for scan…");
                            qrStatusLabel.ForeColor = GetStatusTextColor(muted: true);
                            delayMs = 2000;
                            break;

                        case QrLoginState.AwaitingConfirmation:
                            qrStatusLabel.Text = L.T("QR code scanned. Confirm sign-in on your phone.");
                            qrStatusLabel.ForeColor = GetStatusTextColor();
                            if (!userScanned)
                            {
                                userScanned = true;
                                delayMs = 5000;
                            }
                            break;

                        case QrLoginState.Authorized:
                        {
                            qrStatusLabel.Text = L.T("Signed in!");
                            qrStatusLabel.ForeColor = GetStatusTextColor();

                            await _apiClient.RefreshLoginAsync();

                            UserAccountInfo? userInfo = null;
                            try
                            {
                                userInfo = await _apiClient.GetUserAccountAsync();
                                System.Diagnostics.Debug.WriteLine($"[LoginForm QR] 用户信息获取成功: 昵称={userInfo?.Nickname}, ID={userInfo?.UserId}, VipType={userInfo?.VipType}");
                            }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine($"[LoginForm QR] ⚠️ 获取用户信息失败: {ex.Message}");
                                qrStatusLabel.Text = L.T("Signed in. Some account details could not be loaded.");
                            }

                            if (userInfo != null)
                            {
                                _apiClient.ApplyLoginProfile(userInfo);
                            }

                            // ⭐⭐⭐ 新增：调用 CompleteLoginAsync 进行会话预热
                            // 构造 LoginResult 对象以便进行会话预热
                            try
                            {
                                var loginResult = new LoginResult
                                {
                                    Code = 200,
                                    Cookie = result.Cookie ?? _apiClient.GetCurrentCookieString(),
                                    UserId = userInfo?.UserId.ToString() ?? "0",
                                    Nickname = userInfo?.Nickname ?? L.T("NetEase Cloud Music user"),
                                    VipType = userInfo?.VipType ?? 0,
                                    AvatarUrl = userInfo?.AvatarUrl
                                };

                                await _apiClient.CompleteLoginAsync(loginResult);
                                System.Diagnostics.Debug.WriteLine("[LoginForm QR] ✅ CompleteLoginAsync 调用成功");
                            }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine($"[LoginForm QR] ⚠️ CompleteLoginAsync 失败（不影响登录）: {ex.Message}");
                            }

                            var eventArgs = new LoginSuccessEventArgs
                            {
                                Cookie = result.Cookie ?? _apiClient.GetCurrentCookieString(),
                                UserId = userInfo?.UserId.ToString() ?? "0",
                                Nickname = userInfo?.Nickname ?? L.T("NetEase Cloud Music user"),
                                VipType = userInfo?.VipType ?? 0,
                                AvatarUrl = userInfo?.AvatarUrl ?? string.Empty
                            };

                            await CompleteLoginAsync(eventArgs);
                            System.Diagnostics.Debug.WriteLine("[LoginForm QR] ========== 登录流程结束 ==========");
                            return;
                        }

                        case QrLoginState.Expired:
                            qrStatusLabel.Text = L.T("QR code expired. Refresh the code.");
                            qrStatusLabel.ForeColor = GetStatusTextColor();
                            refreshQrButton.Enabled = true;
                            return;

                        case QrLoginState.RiskControl:
                        {
                            string friendlyMessage = BuildQrFailureMessage(result);
                            qrStatusLabel.Text = friendlyMessage;
                            qrStatusLabel.ForeColor = GetStatusTextColor();
                            refreshQrButton.Enabled = true;

                            if (!string.IsNullOrEmpty(result.RedirectUrl) && !_riskLinkPromptShown)
                            {
                                _riskLinkPromptShown = true;
                                System.Diagnostics.Debug.WriteLine($"[LoginForm] 风控提示链接: {result.RedirectUrl}");
                                try
                                {
                                    var promptResult = MessageBox.Show(
                                        L.F($"{friendlyMessage}\n\nOpen the security verification link from NetEase Cloud Music?"),
                                        L.T("Sign-in restricted"),
                                        MessageBoxButtons.YesNo,
                                        MessageBoxIcon.Warning);
                                    if (promptResult == DialogResult.Yes)
                                    {
                                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                                        {
                                            FileName = result.RedirectUrl,
                                            UseShellExecute = true
                                        });
                                    }
                                }
                                catch (Exception openEx)
                                {
                                    System.Diagnostics.Debug.WriteLine($"[LoginForm] 打开安全验证链接失败: {openEx.Message}");
                                }
                            }
                            return;
                        }

                        case QrLoginState.Canceled:
                            qrStatusLabel.Text = L.T("QR code sign-in canceled");
                            qrStatusLabel.ForeColor = GetStatusTextColor();
                            refreshQrButton.Enabled = true;
                            return;

                        case QrLoginState.Error:
                        default:
                        {
                            string friendlyMessage = BuildQrFailureMessage(result);
                            qrStatusLabel.Text = friendlyMessage;
                            qrStatusLabel.ForeColor = GetStatusTextColor();
                            refreshQrButton.Enabled = true;
                            return;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 任务被取消，正常退出
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    qrStatusLabel.Text = L.F($"Check failed. {ex.Message}");
                    qrStatusLabel.ForeColor = GetStatusTextColor();
                    refreshQrButton.Enabled = true;
                }
            }
        }

        private static Bitmap CreateQrBitmap(string qrUrl, int targetWidth, int targetHeight)
        {
            int targetSize = Math.Max(1, Math.Min(targetWidth, targetHeight));
            if (targetSize <= 1)
            {
                targetSize = 300;
            }

            using (var qrGenerator = new QRCodeGenerator())
            using (var qrCodeData = qrGenerator.CreateQrCode(qrUrl, QRCodeGenerator.ECCLevel.Q))
            using (var qrCode = new QRCode(qrCodeData))
            {
                int moduleCount = qrCodeData.ModuleMatrix?.Count ?? 0;
                if (moduleCount <= 0)
                {
                    moduleCount = 1;
                }

                int pixelsPerModule = Math.Max(1, targetSize / moduleCount);
                using (var raw = qrCode.GetGraphic(pixelsPerModule))
                {
                    if (raw.Width == targetSize && raw.Height == targetSize)
                    {
                        return (Bitmap)raw.Clone();
                    }

                    var canvas = new Bitmap(targetSize, targetSize);
                    using (var g = Graphics.FromImage(canvas))
                    {
                        g.Clear(ThemeManager.Current.SurfaceBackground);
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.SmoothingMode = SmoothingMode.None;
                        int offsetX = (targetSize - raw.Width) / 2;
                        int offsetY = (targetSize - raw.Height) / 2;
                        g.DrawImage(raw, new Rectangle(offsetX, offsetY, raw.Width, raw.Height));
                    }
                    return canvas;
                }
            }
        }

        private void SetQrImage(Bitmap? qrImage)
        {
            var old = qrPictureBox.Image;
            qrPictureBox.Image = null;
            if (old != null)
            {
                old.Dispose();
            }

            qrPictureBox.SizeMode = PictureBoxSizeMode.Zoom;
            qrPictureBox.Image = qrImage;
        }

        private void UpdateQrLayout()
        {
            if (qrTabPage == null || qrPictureBox == null || qrStatusLabel == null || refreshQrButton == null)
            {
                return;
            }

            int pageWidth = Math.Max(1, qrTabPage.ClientSize.Width);
            int pageHeight = Math.Max(1, qrTabPage.ClientSize.Height);

            int gap = LogicalToDeviceUnits(12);
            int topPadding = LogicalToDeviceUnits(20);
            int sidePadding = LogicalToDeviceUnits(20);
            int labelWidth = Math.Max(1, pageWidth - sidePadding * 2);
            int labelHeight = Math.Max(LogicalToDeviceUnits(30), TextRenderer.MeasureText(
                qrStatusLabel.Text, qrStatusLabel.Font, new Size(labelWidth, int.MaxValue), TextFormatFlags.WordBreak).Height);
            int buttonHeight = Math.Max(LogicalToDeviceUnits(40), refreshQrButton.PreferredSize.Height);
            int bottomArea = labelHeight + buttonHeight + gap * 3;

            int availableWidth = Math.Max(1, pageWidth - sidePadding * 2);
            int availableHeight = Math.Max(1, pageHeight - topPadding - bottomArea);
            int size = Math.Min(availableWidth, availableHeight);

            qrPictureBox.Size = new Size(size, size);
            qrPictureBox.Location = new Point((pageWidth - size) / 2, topPadding);

            int labelY = qrPictureBox.Bottom + gap;
            qrStatusLabel.Location = new Point(sidePadding, labelY);
            qrStatusLabel.Size = new Size(labelWidth, labelHeight);

            int buttonY = labelY + labelHeight + gap;
            int buttonWidth = Math.Min(labelWidth, Math.Max(LogicalToDeviceUnits(180), refreshQrButton.PreferredSize.Width));
            refreshQrButton.Size = new Size(buttonWidth, buttonHeight);
            refreshQrButton.Location = new Point((pageWidth - buttonWidth) / 2, buttonY);
        }

        private void UpdateWebLayout()
        {
            if (webTopPanel == null || webReloadButton == null || webStatusLabel == null)
            {
                return;
            }

            webReloadButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            webStatusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            int panelWidth = Math.Max(1, webTopPanel.ClientSize.Width);
            int rightPadding = LogicalToDeviceUnits(16);
            int leftPadding = LogicalToDeviceUnits(12);

            webReloadButton.Location = new Point(panelWidth - webReloadButton.Width - rightPadding, webReloadButton.Location.Y);
            webStatusLabel.Location = new Point(leftPadding, webStatusLabel.Location.Y);
            webStatusLabel.Size = new Size(Math.Max(100, panelWidth - webReloadButton.Width - leftPadding - rightPadding - 12), webStatusLabel.Height);
        }

        private string BuildQrFailureMessage(QrLoginPollResult result)
        {
            if (result == null)
            {
                return L.T("Sign-in failed. Unknown QR code status.");
            }

            if (!string.IsNullOrEmpty(result.Message) &&
                (result.State == QrLoginState.RiskControl || result.State == QrLoginState.Error))
            {
                return L.F($"QR sign-in failed. {result.Message}");
            }

            switch (result.State)
            {
                case QrLoginState.Expired:
                    return L.T("QR code expired. Refresh and scan again.");
                case QrLoginState.Canceled:
                    return L.T("QR code sign-in canceled");
                case QrLoginState.RiskControl:
                    return L.T("Sign-in failed. Try a different method or update the app and retry.");
                case QrLoginState.Error:
                    if (!string.IsNullOrEmpty(result.Message))
                    {
                        return L.F($"QR sign-in failed. {result.Message}");
                    }
                    break;
            }

            switch (result.RawCode)
            {
                case 8605:
                    return L.T("Sign-in failed. This QR code is no longer valid. Refresh and scan again.");
                case 8606:
                    return L.T("Too many QR code requests. Try again later.");
                case 8620:
                    return L.T("Sign-in requires additional verification. Follow the instructions on your phone.");
                case 8821:
                    return L.T("NetEase Cloud Music requires an updated official app or a different sign-in method.");
                default:
                    return L.F($"Sign-in failed. The server returned status code {result.RawCode}.");
            }
        }

        private void refreshQrButton_Click(object sender, EventArgs e)
        {
            LoadQrCodeAsync().SafeFireAndForget("Login QR refresh");
        }

        #endregion

        #region 官方网页登录

        /// <summary>
        /// 确保为 WebView2 创建隔离的、一次性使用的用户数据目录，避免沿用旧 Cookie。
        /// </summary>
        private async Task EnsureWebViewEnvironmentAsync()
        {
            if (_webEnvironment != null && webLoginView.CoreWebView2 != null)
            {
                return;
            }

            string libsDir = Utils.PathHelper.LibsDirectory;
            _webUserDataFolder = Path.Combine(libsDir, "LoginSessions", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_webUserDataFolder);
            _webEnvironment = await CoreWebView2Environment.CreateAsync(null, _webUserDataFolder);
            string ownedFolder = _webUserDataFolder;
            _webEnvironment.BrowserProcessExited += (_, _) =>
            {
                try { Directory.Delete(ownedFolder, true); }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            };
            var options = _webEnvironment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            await webLoginView.EnsureCoreWebView2Async(_webEnvironment, options);
        }

        /// <summary>
        /// The initial profile is already isolated. A manual refresh clears this session's
        /// cookies and web login cache without asynchronously clearing the entire browser profile.
        /// </summary>
        private async Task ClearWebViewDataAsync()
        {
            try
            {
                if (webLoginView.CoreWebView2 != null)
                {
                    webLoginView.CoreWebView2.CookieManager.DeleteAllCookies();
                    if (Uri.TryCreate(webLoginView.CoreWebView2.Source, UriKind.Absolute, out var source) && source.Host == "music.163.com")
                        await webLoginView.CoreWebView2.ExecuteScriptAsync("(()=>{try{localStorage.clear();sessionStorage.clear();}catch(_){}return true;})()");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WebLogin] 清理浏览数据失败: {ex.Message}");
            }
        }

        private async Task InitializeWebLoginAsync(bool forceNavigate = false)
        {
            if (IsDisposed || Disposing)
            {
                return;
            }

            UpdateWebStatus(L.T("Opening the official sign-in page…"), Color.Gray);

            try
            {
                if (!_webLoginInitialized)
                {
                    await EnsureWebViewEnvironmentAsync();
                    ConfigureWebViewForLogin(webLoginView.CoreWebView2);
                    _webLoginInitialized = true;
                }

                // Current WebView2 initializes Source to about:blank. That is still an
                // uninitialized login page, not a reason to skip the first navigation.
                if (forceNavigate || webLoginView.Source == null ||
                    string.Equals(webLoginView.Source.AbsoluteUri, "about:blank", StringComparison.OrdinalIgnoreCase))
                {
                    _webLoginCompleted = false;
                    _webLoginProcessing = false;
                    _webReloadedAfterFailure = false;
                    _webAutoLoginClicked = false;

                    await ClearWebViewDataAsync();

                    if (!_webPreheated || forceNavigate)
                    {
                        _webPreheatInProgress = true;
                        webLoginView.Source = new Uri(WebPreheatUrl);
                        UpdateWebStatus(L.T("Preparing sign-in…"), Color.Gray);
                    }
                    else
                    {
                        webLoginView.Source = new Uri(WebLoginUrl);
                    }
                }
            }
            catch (WebView2RuntimeNotFoundException)
            {
                if (_webRuntimeInstallAttempted)
                {
                    UpdateWebStatus(L.T("WebView2 Runtime is missing. Install it and try again."), Color.Red);
                    MessageBox.Show(
                        L.T("Install Microsoft Edge WebView2 Runtime to use web sign-in."),
                        L.T("Missing component"),
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                    return;
                }

                _webRuntimeInstallAttempted = true;
                UpdateWebStatus(L.T("Installing the missing WebView2 Runtime…"), Color.OrangeRed);

                bool installed = await TryInstallWebView2RuntimeAsync();
                if (installed)
                {
                    UpdateWebStatus(L.T("WebView2 installed. Reloading the sign-in page…"), Color.Gray);
                    _webLoginInitialized = false;
                    await InitializeWebLoginAsync(forceNavigate);
                    return;
                }

                UpdateWebStatus(L.T("WebView2 Runtime is missing. Install it and try again."), Color.Red);
            }
            catch (Exception ex)
            {
                UpdateWebStatus(L.F($"Could not start web sign-in. {ex.Message}"), Color.Red);
                System.Diagnostics.Debug.WriteLine($"[WebLogin] 初始化失败: {ex.Message}");
            }
        }

        private async Task<bool> TryInstallWebView2RuntimeAsync()
        {
            DependencyInstallResult? result = null;
            using (var dialog = new DependencyInstallDialog(L.T("Preparing web sign-in"), L.T("Downloading and installing WebView2 Runtime…")))
            {
                dialog.Shown += async (_, __) =>
                {
                    try
                    {
                        var progress = new Progress<DependencyInstallProgress>(dialog.UpdateProgress);
                        string downloadDir = Path.Combine(Path.GetTempPath(), "YTPlayer", "Installers");
                        result = await DependencyInstaller.InstallWebView2RuntimeAsync(downloadDir, progress, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        result = new DependencyInstallResult(false, ex.Message ?? L.T("Installation failed."));
                    }
                    finally
                    {
                        dialog.AllowClose();
                        dialog.Close();
                    }
                };

                dialog.ShowDialog(this);
            }

            if (result != null && result.Success)
            {
                return true;
            }

            string errorMessage = result?.ErrorMessage ?? L.T("WebView2 Runtime installation failed.");
            var prompt = MessageBox.Show(
                L.F($"Could not install WebView2 Runtime automatically.\n\n{errorMessage}\n\nOpen the official download page?"),
                L.T("Missing component"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Error);

            if (prompt == DialogResult.Yes)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = WebView2DownloadUrl,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[WebLogin] 打开 WebView2 下载页面失败: {ex.Message}");
                }
            }

            return false;
        }

        private void ConfigureWebViewForLogin(CoreWebView2? core)
        {
            if (core == null)
            {
                return;
            }

            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsWebMessageEnabled = false;

            core.WebResourceResponseReceived += WebLoginView_WebResourceResponseReceived;
            core.NavigationCompleted += WebLoginView_NavigationCompleted;
            core.NewWindowRequested += WebLoginView_NewWindowRequested;
        }

        private async void WebLoginView_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            // 如果刚完成预热，立即导航正式页面
            if (_webPreheatInProgress)
            {
                _webPreheatInProgress = false;
                _webPreheated = e.IsSuccess;
                webLoginView.Source = new Uri(WebLoginUrl);
                return;
            }

            if (e.IsSuccess)
            {
                UpdateWebStatus(L.T("Page loaded. Opening the sign-in dialog…"), Color.Blue);

                // 首次成功加载后，确保按钮文案切换为刷新
                if (!string.Equals(webReloadButton.Text, L.T("Refresh page"), StringComparison.Ordinal))
                {
                    webReloadButton.Text = L.T("Refresh page");
                }

                if (_webAutoLoginRequested && !_webAutoLoginClicked && webLoginView.CoreWebView2 != null)
                {
                    _webAutoLoginClicked = true;
                    _webAutoLoginRequested = false;
                    try
                    {
                        const string clickLoginScript = @"
(() => {
  if (window.__ytp_login_auto_clicking) return 'running';
  window.__ytp_login_auto_clicking = true;
  let attempts = 0;
  const selectors = [
    'a[href*=""#/login""]',
    'a[href*=""login""]',
    'a[class*=""login""]',
    '#g-topbar .login',
    'a[data-action*=""login""]',
    'button[class*=""login""]'
  ];
  const tryClick = () => {
    attempts++;
    const candidates = [];
    selectors.forEach(sel => document.querySelectorAll(sel).forEach(el => candidates.push(el)));
    document.querySelectorAll('a,button').forEach(el => {
      const t = (el.textContent || '').trim();
      if (t === '登录' || t === '登入' || t.toLowerCase() === 'login') candidates.push(el);
    });
    const btn = candidates.find(el => el instanceof HTMLElement);
    if (btn) {
      btn.focus();
      ['mouseover','mousedown','mouseup','click','keydown','keyup'].forEach(type => {
        const evt = new MouseEvent(type, { bubbles: true, cancelable: true, view: window });
        if (type === 'keydown' || type === 'keyup') {
          const kev = new KeyboardEvent(type, { key: 'Enter', code: 'Enter', bubbles: true, cancelable: true });
          btn.dispatchEvent(kev);
        } else {
          btn.dispatchEvent(evt);
        }
      });
      clearInterval(timer);
      window.__ytp_login_auto_clicking = false;
      return 'clicked';
    }
    if (attempts > 20) {
      clearInterval(timer);
      window.__ytp_login_auto_clicking = false;
      return 'not-found';
    }
    return 'waiting';
  };
  const timer = setInterval(tryClick, 350);
  return 'start';
})();";
                        await webLoginView.CoreWebView2.ExecuteScriptAsync(clickLoginScript);
                        UpdateWebStatus(L.T("Waiting for the sign-in dialog to open…"), Color.Blue);
                        await WaitForLoginModalAndShowAsync();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[WebLogin] 自动点击登录失败: {ex.Message}");
                        UpdateWebStatus(L.T("Page loaded. Select Sign in at the top right."), Color.Blue);
                        await WaitForLoginModalAndShowAsync();
                    }
                }
                else
                {
                    await WaitForLoginModalAndShowAsync();
                }
            }
            else
            {
                if (!_webReloadedAfterFailure)
                {
                    _webReloadedAfterFailure = true;
                    UpdateWebStatus(L.T("Could not load. Retrying automatically…"), Color.OrangeRed);
                    webLoginView.Reload();
                }
                else
                {
                    UpdateWebStatus(L.F($"Could not load the sign-in page. {e.WebErrorStatus}. Select “Refresh page” to retry."), Color.Red);
                }
            }
        }

        private async void WebLoginView_WebResourceResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            try
            {
                await RecordWebLoginResponseAsync(e);
                if (_webLoginCompleted) return;

                if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var responseUri) && responseUri.Scheme == "https" &&
                    _webCookieDomains.Any(domain => new Uri(domain).Host == responseUri.Host))
                {
                    await TryCaptureLoginCookiesAsync("resp:" + LoginDiagnostics.SafeRoute(responseUri));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WebLogin] 捕获响应失败: {ex.Message}");
            }
        }

        private async void webReloadButton_Click(object sender, EventArgs e)
        {
            // 后台加载，待流程完成再显示
            webLoginView.Visible = false;

            // 切换按钮文案为刷新
            if (!string.Equals(webReloadButton.Text, L.T("Refresh page"), StringComparison.Ordinal))
            {
                webReloadButton.Text = L.T("Refresh page");
            }

            // 用户主动点击后，允许自动打开登录模态框
            _webAutoLoginRequested = true;

            await InitializeWebLoginAsync(forceNavigate: true);
        }

        private async Task<bool> TryCaptureLoginCookiesAsync(string hint)
        {
            if (_webLoginCompleted || _webLoginProcessing)
            {
                return false;
            }

            if (webLoginView.CoreWebView2 == null)
            {
                return false;
            }

            _webLoginProcessing = true;
            try
            {
                var manager = webLoginView.CoreWebView2.CookieManager;
                var cookieList = new List<CoreWebView2Cookie>();

                foreach (var domain in _webCookieDomains)
                {
                    try
                    {
                        var items = await manager.GetCookiesAsync(domain);
                        if (items != null && items.Count > 0)
                        {
                            cookieList.AddRange(items);
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[WebLogin] 获取 {domain} Cookie 失败: {ex.Message}");
                    }
                }

                var musicUCookie = cookieList.FirstOrDefault(c => c.Name == "MUSIC_U" && !string.IsNullOrEmpty(c.Value));
                if (musicUCookie == null)
                {
                    return false;
                }

                string cookieString = BuildCookieString(cookieList);
                System.Diagnostics.Debug.WriteLine($"[WebLogin] 捕获到 MUSIC_U，来源={hint}，长度={musicUCookie.Value.Length}");

                _apiClient.PrepareForLogin();
                _apiClient.SetCookieString(cookieString);
                UpdateWebStatus(L.T("Verifying sign-in…"), Color.DarkSlateBlue);

                try
                {
                    await _apiClient.RefreshLoginAsync();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[WebLogin] RefreshLoginAsync 失败（继续尝试）: {ex.Message}");
                }

                var status = await _apiClient.GetLoginStatusAsync();
                if (status != null && status.IsLoggedIn)
                {
                    UserAccountInfo? userInfo = status.AccountDetail;
                    try
                    {
                        if (userInfo == null)
                        {
                            userInfo = await _apiClient.GetUserAccountAsync();
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[WebLogin] 获取用户信息失败: {ex.Message}");
                    }

                    if (userInfo != null)
                    {
                        _apiClient.ApplyLoginProfile(userInfo);
                    }

                    var loginResult = new LoginResult
                    {
                        Code = 200,
                        Cookie = _apiClient.GetCurrentCookieString(),
                        UserId = userInfo?.UserId.ToString() ?? status.AccountId?.ToString() ?? "0",
                        Nickname = userInfo?.Nickname ?? status.Nickname ?? L.T("NetEase Cloud Music user"),
                        VipType = userInfo?.VipType ?? status.VipType,
                        AvatarUrl = userInfo?.AvatarUrl ?? status.AvatarUrl ?? string.Empty
                    };

                    try
                    {
                        await _apiClient.CompleteLoginAsync(loginResult);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[WebLogin] CompleteLoginAsync 异常: {ex.Message}");
                    }

                    UpdateWebStatus(L.T("Signed in. Returning to the player…"), Color.Green);
                    _webLoginCompleted = true;

                    var eventArgs = new LoginSuccessEventArgs
                    {
                        Cookie = loginResult.Cookie ?? _apiClient.GetCurrentCookieString(),
                        UserId = loginResult.UserId ?? "0",
                        Nickname = loginResult.Nickname ?? L.T("NetEase Cloud Music user"),
                        VipType = loginResult.VipType,
                        AvatarUrl = loginResult.AvatarUrl ?? string.Empty
                    };

                    await CompleteLoginAsync(eventArgs);
                    return true;
                }

                UpdateWebStatus(L.T("You are not signed in yet. Verify your phone number below and select “Finish sign-in”."), Color.DarkOrange);
                return false;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WebLogin] 捕获登录信息异常: {ex.Message}");
                UpdateWebStatus(L.F($"Could not retrieve sign-in details. {ex.Message}"), Color.Red);
                return false;
            }
            finally
            {
                _webLoginProcessing = false;
            }
        }

        /// <summary>
        /// 后台等待登录模态框出现并聚焦其第一个可聚焦元素，然后再显示 WebView。
        /// </summary>
        private async Task WaitForLoginModalAndShowAsync()
        {
            if (webLoginView.CoreWebView2 == null)
            {
                webLoginView.Visible = true;
                webLoginView.Focus();
                return;
            }

            const string focusCheckScript = @"
(() => {
  const dialog = document.querySelector('[role=""dialog""], .mrc-modal-container, .ant-modal-content');
  if (!dialog) return 'none';
  const first = dialog.querySelector('input,button,a,[tabindex]');
  if (first) { first.focus(); return 'dialog-focused'; }
  if (dialog.focus) dialog.focus();
  return 'dialog';
})();";

            const string clickOtherModeScript = @"
(() => {
  const dialog = document.querySelector('[role=""dialog""], .mrc-modal-container, .ant-modal-content');
  if (!dialog) return 'no-modal';
  const texts = ['其他登录', '其他登录模式', '其他方式'];
  const target = Array.from(dialog.querySelectorAll('a,button')).find(el => {
    const t = (el.textContent || '').trim();
    return texts.some(x => t.includes(x));
  });
  if (target) {
    ['mouseover','mousedown','mouseup','click'].forEach(type => {
      const evt = new MouseEvent(type, { bubbles: true, cancelable: true, view: window });
      target.dispatchEvent(evt);
    });
    return 'clicked';
  }
  return 'not-found';
})();";

            const string isolateModalScript = @"
(() => {
  const dialog = document.querySelector('[role=""dialog""], .mrc-modal-container, .ant-modal-content');
  if (!dialog) return 'no-modal';
  const bodyKids = Array.from(document.body.children);
  bodyKids.forEach(el => { if (!el.contains(dialog) && !dialog.contains(el)) el.style.display = 'none'; });
  document.body.style.background = '#ffffff';
  return 'isolated';
})();";

            for (int i = 0; i < 20; i++)
            {
                try
                {
                    // 尝试点击“其他登录模式”，让登录方式列表直接展开
                    await webLoginView.CoreWebView2.ExecuteScriptAsync(clickOtherModeScript);

                    // 隔离只显示模态框，隐藏页面其它元素
                    await webLoginView.CoreWebView2.ExecuteScriptAsync(isolateModalScript);

                    string result = await webLoginView.CoreWebView2.ExecuteScriptAsync(focusCheckScript);
                    if (!string.IsNullOrEmpty(result) && result.Contains("dialog"))
                    {
                        break;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[WebLogin] 等待登录框异常: {ex.Message}");
                    break;
                }

                await Task.Delay(400);
            }

            // 显示 WebView，并再尝试一次聚焦以确保可见时焦点正确
            webLoginView.Visible = true;
            webLoginView.Focus();
            try
            {
                await webLoginView.CoreWebView2.ExecuteScriptAsync(isolateModalScript);
                await webLoginView.CoreWebView2.ExecuteScriptAsync(focusCheckScript);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WebLogin] 显示后聚焦登录框失败: {ex.Message}");
            }
        }

        private string BuildCookieString(IEnumerable<CoreWebView2Cookie> cookies)
        {
            return string.Join("; ",
                cookies
                    .Where(c => !string.IsNullOrEmpty(c.Name))
                    .Select(c => $"{c.Name}={c.Value}")
                    .Distinct());
        }

        private void UpdateWebStatus(string text, Color? color = null)
        {
            if (IsDisposed || Disposing)
            {
                return;
            }

            if (webStatusLabel.InvokeRequired)
            {
                if (!webStatusLabel.IsHandleCreated)
                {
                    return;
                }

                webStatusLabel.Invoke(new Action(() => UpdateWebStatus(text, color)));
                return;
            }

            ThemePalette palette = ThemeManager.Current;
            bool muted = color.HasValue && IsMutedStatusColor(color.Value);
            webStatusLabel.Text = text;
            webStatusLabel.ForeColor = muted ? palette.TextSecondary : palette.TextPrimary;
        }

        private static bool IsMutedStatusColor(Color color)
        {
            return color.ToArgb() == Color.Gray.ToArgb();
        }

        private static Color GetStatusTextColor(bool muted = false)
        {
            ThemePalette palette = ThemeManager.Current;
            return muted ? palette.TextSecondary : palette.TextPrimary;
        }

        #endregion

        /// <summary>
        /// 统一处理登录成功后的事件派发与窗口关闭
        /// </summary>
        private async Task CompleteLoginAsync(LoginSuccessEventArgs eventArgs)
        {
            if (eventArgs == null)
            {
                return;
            }

            try
            {
                string cookieSnapshot = _apiClient.GetCurrentCookieString();
                if (!string.IsNullOrEmpty(cookieSnapshot))
                {
                    eventArgs.Cookie = cookieSnapshot;
                }

                _qrCheckCancellation?.Cancel();

                Action raiseEvent = () =>
                {
                    System.Diagnostics.Debug.WriteLine("[LoginForm] 准备触发 LoginSuccess 事件");
                    LoginSuccess?.Invoke(this, eventArgs);
                    System.Diagnostics.Debug.WriteLine("[LoginForm] LoginSuccess 事件派发完成");
                };

                if (this.InvokeRequired && this.IsHandleCreated)
                {
                    this.Invoke(raiseEvent);
                }
                else
                {
                    raiseEvent();
                }

                await Task.Delay(300);

                Action closeAction = () =>
                {
                    if (IsDisposed || Disposing)
                    {
                        System.Diagnostics.Debug.WriteLine("[LoginForm] 窗体已释放，跳过关闭操作");
                        return;
                    }

                    System.Diagnostics.Debug.WriteLine("[LoginForm] 设置 DialogResult=OK 并关闭窗体");
                    this.DialogResult = DialogResult.OK;
                    this.Close();
                };

                if (this.InvokeRequired && this.IsHandleCreated)
                {
                    this.Invoke(closeAction);
                }
                else
                {
                    closeAction();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[LoginForm] CompleteLoginAsync 异常: {ex.Message}");
                if (!IsDisposed && !Disposing)
                {
                    MessageBox.Show(L.F($"Signed in, but could not refresh the interface. {ex.Message}"), L.T("Information"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
    }

    /// <summary>
    /// 登录成功事件参数
    /// </summary>
    public class LoginSuccessEventArgs : EventArgs
    {
        public string Cookie { get; set; } = string.Empty;
        public string UserId { get; set; } = string.Empty;
        public string Nickname { get; set; } = string.Empty;
        public int VipType { get; set; }
        public string AvatarUrl { get; set; } = string.Empty;
    }
}




