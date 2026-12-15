using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.Automation;
using YTPlayer.Core;
using YTPlayer.Core.Auth;
using YTPlayer.Utils;

namespace YTPlayer.Forms
{
    public partial class LoginForm
    {
        private readonly TabPage _phoneTab = new TabPage(L.T("Phone")) { Name = "phoneTabPage", AutoScroll = true };
        private readonly TabPage _weChatTab = new TabPage(L.T("WeChat")) { Name = "weChatTabPage" };
        private readonly TextBox _countryCode = new TextBox { Text = "86", MaxLength = 4, AccessibleName = L.T("Country code without the plus sign"), Dock = DockStyle.Fill };
        private readonly TextBox _phone = new TextBox { MaxLength = 15, AccessibleName = L.T("Phone number"), Dock = DockStyle.Fill };
        private readonly TextBox _captcha = new TextBox { MaxLength = 8, AccessibleName = L.T("SMS code"), Dock = DockStyle.Fill };
        private readonly Button _sendCaptcha = new Button { Text = L.T("&Send code"), AutoSize = true, TabIndex = 6 };
        private readonly Button _phoneSubmit = new Button { Text = L.T("Sign in (&L)"), AutoSize = true, TabIndex = 7 };
        private readonly Label _phoneStatus = new Label { Text = L.T("Enter your phone number and request a code to sign in."), AutoSize = true, AccessibleRole = AccessibleRole.StaticText };
        private readonly PictureBox _weChatPicture = new PictureBox { Size = new Size(280, 280), SizeMode = PictureBoxSizeMode.Zoom,
            AccessibleName = L.T("Sign-in QR code. Scan with WeChat on your phone."), TabStop = false };
        private static string WeChatIdleMessage => L.T("Select “Load WeChat QR code” to sign in.");
        private readonly Label _weChatStatus = new Label { Text = WeChatIdleMessage, AutoSize = true,
            AccessibleRole = AccessibleRole.StaticText, TabIndex = 1 };
        private readonly Button _refreshWeChat = new Button { Text = L.T("&Load WeChat QR code"),
            AccessibleName = L.T("Load WeChat QR code"), AutoSize = true, TabIndex = 0 };
        private CancellationTokenSource? _interactiveCancellation;
        private readonly System.Windows.Forms.Timer _smsTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        private const int SmsCooldownSeconds = 60;
        private long? _smsCooldownStartedAt;
        private bool _phoneBusy;
        private bool _weChatLoading;
        private bool _interactiveCompleted;

        private void InitializeInteractiveLogin()
        {
            loginTabControl.TabPages.Insert(1, _phoneTab);
            loginTabControl.TabPages.Insert(2, _weChatTab);
            var phoneLayout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(24), ColumnCount = 2 };
            phoneLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            phoneLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddPhoneField(phoneLayout, L.T("&Country code"), _countryCode, 0);
            AddPhoneField(phoneLayout, L.T("&Phone number"), _phone, 1);
            AddPhoneField(phoneLayout, L.T("Verification code (&V)"), _captcha, 2);
            phoneLayout.Controls.Add(_sendCaptcha, 1, 3);
            phoneLayout.Controls.Add(_phoneSubmit, 1, 4);
            phoneLayout.Controls.Add(_phoneStatus, 0, 5); phoneLayout.SetColumnSpan(_phoneStatus, 2);
            _phoneTab.Controls.Add(phoneLayout);
            phoneLayout.ClientSizeChanged += (_, _) => _phoneStatus.MaximumSize = new Size(Math.Max(120, phoneLayout.ClientSize.Width - phoneLayout.Padding.Horizontal - 8), 0);
            var weChatLayout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, AutoScroll = true, Padding = new Padding(24) };
            _weChatPicture.Visible = false;
            weChatLayout.Controls.AddRange(new Control[] { _refreshWeChat, _weChatStatus, _weChatPicture });
            _weChatTab.Controls.Add(weChatLayout);
            weChatLayout.ClientSizeChanged += (_, _) => _weChatStatus.MaximumSize = new Size(Math.Max(120, weChatLayout.ClientSize.Width - weChatLayout.Padding.Horizontal - 8), 0);
            _sendCaptcha.Click += async (_, _) => await SendPhoneCaptchaAsync();
            _phoneSubmit.Click += async (_, _) => await SubmitPhoneLoginAsync();
            _refreshWeChat.Click += async (_, _) => await LoadWeChatAsync();
            _smsTimer.Tick += (_, _) => UpdateSmsCountdown();
            _captcha.KeyDown += async (_, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.Handled = true; e.SuppressKeyPress = true; await SubmitPhoneLoginAsync(); }
            };
        }

        private static void AddPhoneField(TableLayoutPanel layout, string label, Control control, int row)
        {
            layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 10, 12, 10), TabIndex = row * 2 }, 0, row);
            control.TabIndex = row * 2 + 1; control.Margin = new Padding(3, 8, 3, 8);
            layout.Controls.Add(control, 1, row);
        }

        private CancellationToken BeginInteractiveOperation()
        {
            CancelInteractiveOperation();
            _interactiveCancellation = new CancellationTokenSource();
            return _interactiveCancellation.Token;
        }

        private void CancelInteractiveOperation()
        {
            _interactiveCancellation?.Cancel();
            _interactiveCancellation?.Dispose();
            _interactiveCancellation = null;
        }

        private bool CanUpdateInteractive(CancellationToken token) => !token.IsCancellationRequested && !IsDisposed && !Disposing && !_interactiveCompleted;

        private void SetLoginStatus(Label label, string message, bool important = false)
        {
            if (label.Text == message) return;
            label.Text = message;
            label.AccessibleName = message;
            AccessibilityAnnouncement.TryNotify(this, message, important
                ? AutomationNotificationProcessing.ImportantMostRecent : AutomationNotificationProcessing.MostRecent);
        }

        private void ResetWeChatView()
        {
            _weChatLoading = false;
            _refreshWeChat.Text = L.T("&Load WeChat QR code");
            _refreshWeChat.AccessibleName = L.T("Load WeChat QR code");
            _refreshWeChat.Enabled = true;
            _weChatPicture.Image?.Dispose(); _weChatPicture.Image = null;
            _weChatPicture.Visible = false;
            // Tab changes reset the instructions silently; the loading announcement belongs to
            // the user's explicit button action, not to tab navigation.
            _weChatStatus.Text = WeChatIdleMessage;
            _weChatStatus.AccessibleName = WeChatIdleMessage;
        }

        private void SetPhoneBusy(bool busy)
        {
            _phoneBusy = busy;
            _countryCode.Enabled = _phone.Enabled = _captcha.Enabled = _phoneSubmit.Enabled = !busy;
            UpdateSmsCountdown();
        }

        private void UpdateSmsCountdown()
        {
            int seconds = GetSmsRemainingSeconds();
            _sendCaptcha.Enabled = !_phoneBusy && seconds == 0;
            _sendCaptcha.Text = seconds == 0 ? L.T("&Send code") : L.F($"Resend in {seconds}s");
            if (seconds == 0) _smsTimer.Stop();
        }

        private int GetSmsRemainingSeconds() => _smsCooldownStartedAt.HasValue
            ? CalculateSmsRemainingSeconds(Stopwatch.GetElapsedTime(_smsCooldownStartedAt.Value)) : 0;

        internal static int CalculateSmsRemainingSeconds(TimeSpan elapsed)
        {
            // Bound the floating-point value before converting to int. A monotonic
            // timestamp also keeps wall-clock changes out of this short cooldown.
            return (int)Math.Ceiling(Math.Clamp(SmsCooldownSeconds - elapsed.TotalSeconds, 0d, SmsCooldownSeconds));
        }

        private async Task SendPhoneCaptchaAsync()
        {
            if (_phoneBusy || GetSmsRemainingSeconds() > 0) return;
            var token = BeginInteractiveOperation();
            try
            {
                SetPhoneBusy(true);
                LoginProtocolClient.ValidatePhone(_phone.Text.Trim(), _countryCode.Text.Trim());
                // Reserve the cooldown before dispatch: a timed-out send may still have delivered an SMS.
                _smsCooldownStartedAt = Stopwatch.GetTimestamp(); _smsTimer.Start();
                UpdateSmsCountdown();
                SetLoginStatus(_phoneStatus, L.T("Sending SMS code…"));
                await _apiClient.SendCaptchaAsync(_phone.Text.Trim(), _countryCode.Text.Trim(), token);
                if (!CanUpdateInteractive(token)) return;
                SetLoginStatus(_phoneStatus, L.T("Enter the code we sent by text."));
                _captcha.Focus();
            }
            catch (ArgumentException ex)
            { if (CanUpdateInteractive(token)) { _smsCooldownStartedAt = null; SetLoginStatus(_phoneStatus, ex.Message); } }
            catch (OperationCanceledException)
            { if (CanUpdateInteractive(token)) SetLoginStatus(_phoneStatus, L.T("Request timed out. Check your phone for the code before requesting another one.")); }
            catch (Exception ex)
            { if (CanUpdateInteractive(token)) SetLoginStatus(_phoneStatus, ex.Message); }
            finally
            { if (!IsDisposed && !Disposing) { SetPhoneBusy(false); if (CanUpdateInteractive(token)) _captcha.Focus(); } }
        }

        private async Task SubmitPhoneLoginAsync()
        {
            if (_phoneBusy || _interactiveCompleted) return;
            var token = BeginInteractiveOperation();
            try
            {
                SetPhoneBusy(true);
                SetLoginStatus(_phoneStatus, L.T("Verifying phone sign-in…"));
                var result = await _apiClient.LoginByCaptchaAsync(_phone.Text.Trim(), _captcha.Text.Trim(), _countryCode.Text.Trim(), token);
                if (!CanUpdateInteractive(token)) return;
                if (result.Code != 200) { SetLoginStatus(_phoneStatus, result.Message ?? L.T("Sign-in failed. Try again.")); return; }
                await FinishInteractiveLoginAsync(result);
            }
            catch (OperationCanceledException)
            { if (CanUpdateInteractive(token)) SetLoginStatus(_phoneStatus, L.T("Sign-in timed out. Try again later.")); }
            catch (Exception ex)
            { if (CanUpdateInteractive(token)) SetLoginStatus(_phoneStatus, ex.Message); }
            finally { if (!IsDisposed && !Disposing) SetPhoneBusy(false); }
        }

        private async Task LoadWeChatAsync()
        {
            if (_interactiveCompleted || _weChatLoading || loginTabControl.SelectedTab != _weChatTab) return;
            var token = BeginInteractiveOperation();
            try
            {
                _weChatLoading = true;
                _refreshWeChat.Enabled = false;
                _weChatPicture.Image?.Dispose(); _weChatPicture.Image = null;
                _weChatPicture.Visible = false;
                SetLoginStatus(_weChatStatus, L.T("Loading WeChat QR code"), important: true);
                // Let the UI process the notification before starting the login environment.
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                var session = await _apiClient.CreateWeChatLoginAsync(token);
                var bytes = await _apiClient.GetWeChatQrImageAsync(session, token);
                if (!CanUpdateInteractive(token)) return;
                using (var stream = new MemoryStream(bytes))
                using (var source = Image.FromStream(stream)) _weChatPicture.Image = new Bitmap(source);
                _weChatPicture.Visible = true;
                _weChatLoading = false;
                _refreshWeChat.Text = L.T("&Refresh WeChat QR code");
                _refreshWeChat.AccessibleName = L.T("Refresh WeChat QR code");
                _refreshWeChat.Enabled = true;
                SetLoginStatus(_weChatStatus, L.T("Scan the code with WeChat on your phone, then confirm sign-in."));
                int failures = 0;
                while (CanUpdateInteractive(token))
                {
                    await Task.Delay(1500, token);
                    WeChatLoginPollResult poll;
                    try { poll = await _apiClient.PollWeChatLoginAsync(session, token); failures = 0; }
                    catch (HttpRequestException) when (++failures < 3)
                    { if (CanUpdateInteractive(token)) SetLoginStatus(_weChatStatus, L.T("Connection interrupted. Checking WeChat scan status again…")); continue; }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested && ++failures < 3)
                    { continue; }
                    if (!CanUpdateInteractive(token)) return;
                    switch (poll.Status)
                    {
                        case WeChatLoginStatus.WaitingForScan:
                            SetLoginStatus(_weChatStatus, L.T("Waiting for a WeChat scan…")); break;
                        case WeChatLoginStatus.AwaitingConfirmation:
                            SetLoginStatus(_weChatStatus, L.T("QR code scanned. Confirm in WeChat.")); break;
                        case WeChatLoginStatus.Authorized:
                            if (poll.Login == null) throw new InvalidOperationException(L.T("WeChat sign-in credentials could not be verified."));
                            await FinishInteractiveLoginAsync(poll.Login); return;
                        case WeChatLoginStatus.Denied:
                            SetLoginStatus(_weChatStatus, L.T("Sign-in was canceled in WeChat. Refresh the QR code and try again.")); return;
                        case WeChatLoginStatus.Expired:
                            SetLoginStatus(_weChatStatus, L.T("WeChat QR code expired. Refresh to try again.")); return;
                        default:
                            SetLoginStatus(_weChatStatus, L.F($"WeChat scanning is unavailable. Refresh and try again ({poll.Code}).")); return;
                    }
                }
            }
            catch (OperationCanceledException)
            { if (CanUpdateInteractive(token)) SetLoginStatus(_weChatStatus, L.T("WeChat request timed out. Refresh the QR code.")); }
            catch (Exception ex)
            { if (CanUpdateInteractive(token)) SetLoginStatus(_weChatStatus, L.F($"WeChat sign-in failed. {ex.Message}")); }
            finally
            {
                if (CanUpdateInteractive(token)) { _weChatLoading = false; _refreshWeChat.Enabled = true; }
            }
        }

        private async Task FinishInteractiveLoginAsync(LoginResult result)
        {
            if (_interactiveCompleted) return;
            _interactiveCompleted = true;
            _captcha.Clear();
            await _apiClient.CompleteLoginAsync(result);
            if (IsDisposed || Disposing) return;
            await CompleteLoginAsync(new LoginSuccessEventArgs { Cookie = result.Cookie ?? "", UserId = result.UserId ?? "",
                Nickname = result.Nickname ?? L.T("NetEase Cloud Music user"), AvatarUrl = result.AvatarUrl ?? "", VipType = result.VipType });
        }

        private void DisposeInteractiveLogin()
        {
            CancelInteractiveOperation(); _smsTimer.Dispose();
            _apiClient.ReleaseInteractiveLoginSessionsAsync().SafeFireAndForget("Release login sessions");
            foreach (var popup in _officialLoginPopups.ToArray()) popup.Close();
            _weChatPicture.Image?.Dispose(); _weChatPicture.Image = null;
            _qrCheckCancellation?.Cancel(); _qrCheckCancellation?.Dispose(); _qrCheckCancellation = null;
            qrPictureBox?.Image?.Dispose();
        }
    }
}
