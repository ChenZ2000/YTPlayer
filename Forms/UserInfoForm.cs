using System;
using System.Drawing;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;
using YTPlayer.Utils;
using MessageBox = YTPlayer.MessageBox;
using YTPlayer.Core;
using YTPlayer.Models;

namespace YTPlayer.Forms
{
    /// <summary>
    /// 用户信息对话框 - 语义化网页阅读区域
    /// </summary>
    public partial class UserInfoForm : Form
    {
        private readonly NeteaseApiClient _apiClient;
        private readonly ConfigManager? _configManager;
        private readonly Action? _onLogout;
        private UserAccountInfo? _userInfo;

        public UserInfoForm(NeteaseApiClient apiClient, ConfigManager? configManager = null, Action? onLogout = null)
        {
            _apiClient = apiClient;
            _configManager = configManager;
            _onLogout = onLogout;
            InitializeComponent();
            ThemeManager.ApplyTheme(this);

            // 设置窗体属性
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ShowIcon = false;
            this.Text = L.T("Account information");
            this.KeyPreview = true;
            this.KeyDown += UserInfoForm_KeyDown;

            // 加载用户信息
            this.Load += UserInfoForm_Load;
        }

        private void UserInfoForm_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                Close();
            }
        }

        private async void UserInfoForm_Load(object? sender, EventArgs e)
        {
            await LoadUserInfoAsync();
        }

        /// <summary>
        /// 加载用户信息
        /// </summary>
        private async Task LoadUserInfoAsync()
        {
            try
            {
                loadingLabel.Visible = true;
                infoView.Visible = false;

                _userInfo = await _apiClient.GetUserAccountAsync();
                if (IsDisposed || Disposing) return;

                if (_userInfo != null)
                {
                    infoView.SetDocument(BuildUserDocument(_userInfo));
                    loadingLabel.Visible = false;
                    infoView.Visible = true;
                    infoView.FocusDocument();

                    System.Diagnostics.Debug.WriteLine($"[UserInfoForm] 已加载用户: {_userInfo.Nickname}");
                }
                else
                {
                    MessageBox.Show(L.T("Could not load account details. Try again later."), L.T("Information"),
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    this.Close();
                }
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing) return;
                System.Diagnostics.Debug.WriteLine($"[UserInfoForm] 异常: {ex.Message}");
                MessageBox.Show(L.F($"Could not load account details. {ex.Message}"), L.T("Error"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                this.Close();
            }
        }

        internal static SemanticDocument BuildUserDocument(UserAccountInfo info)
        {
            var basic = new List<string> { L.F($"Nickname: {info.Nickname ?? L.T("Unknown user")}"), L.F($"User ID: {info.UserId}") };
            if (!string.IsNullOrEmpty(info.ArtistName))
            {
                basic.Add(L.F($"Artist name: {info.ArtistName}"));
                if (info.ArtistId.HasValue) basic.Add(L.F($"Artist ID: {info.ArtistId.Value}"));
            }
            basic.Add(L.F($"Gender: {info.GenderName}"));
            var identity = new List<string> { L.F($"Account type: {info.UserTypeName}") };
            if (!string.IsNullOrEmpty(info.AuthTypeDesc)) identity.Add(L.F($"Verification: {info.AuthTypeDesc}"));
            identity.Add(L.F($"Membership: {info.VipTypeName}"));
            identity.Add(L.F($"Level: {info.Level}"));
            var statistics = new List<string> { L.F($"Following: {info.Follows}"), L.F($"Followers: {info.Followers}"),
                L.F($"Posts: {info.EventCount}"), L.F($"Songs played: {info.ListenSongs}") };
            if (info.PlaylistCount > 0) statistics.Add(L.F($"Playlists: {info.PlaylistCount}"));
            if (info.PlaylistBeSubscribedCount > 0) statistics.Add(L.F($"Playlist saves: {info.PlaylistBeSubscribedCount}"));
            if (info.DjProgramCount > 0) statistics.Add(L.F($"DJ episodes: {info.DjProgramCount}"));
            var dates = new List<string>
            {
                info.Birthday.HasValue && info.Birthday.Value.Year > 1900 ? L.F($"Birthday: {info.Birthday.Value:yyyy-MM-dd}") : L.T("Birthday: Not set"),
                info.CreateTime.HasValue ? L.F($"Joined: {info.CreateTime.Value:yyyy-MM-dd HH:mm:ss}") : L.T("Joined: Unknown")
            };
            if (info.CreateDays > 0) dates.Add(L.F($"Days since joining: {info.CreateDays}"));
            return new SemanticDocumentBuilder(L.T("Account information"))
                .Heading(L.T("Profile")).List(basic)
                .Heading(L.T("Identity and membership")).List(identity)
                .Heading(L.T("Bio")).Paragraph(string.IsNullOrWhiteSpace(info.Signature) ? L.T("No bio yet.") : info.Signature)
                .Heading(L.T("Statistics")).List(statistics)
                .Heading(L.T("Dates")).List(dates).Build();
        }

        /// <summary>
        /// 退出登录
        /// </summary>
        private async void logoutButton_Click(object sender, EventArgs e)
        {
            var result = ShowConfirmDialog(
                L.T("Sign out?\n\nAll account information and cookies will be cleared."),
                L.T("Confirm sign-out"));

            if (result != DialogResult.Yes)
            {
                return;
            }

            try
            {
                if (_apiClient != null)
                {
                    await _apiClient.LogoutAsync().ConfigureAwait(true);
                }

                ShowInfoDialog(L.T("Signed out."), L.T("Information"));

                // 调用回调函数通知 MainForm 刷新本地状态
                _onLogout?.Invoke();

                this.Close();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[UserInfoForm] 退出登录异常: {ex.Message}");
                MessageBox.Show(L.F($"Could not sign out. {ex.Message}"), L.T("Error"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void closeButton_Click(object sender, EventArgs e)
        {
            this.Close();
        }

        private DialogResult ShowInfoDialog(string text, string caption)
        {
            return MessageBox.Show(this, text, caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private DialogResult ShowConfirmDialog(string text, string caption)
        {
            return MessageBox.Show(this, text, caption, MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        }

    }
}


