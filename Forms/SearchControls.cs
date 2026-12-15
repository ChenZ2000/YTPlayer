using System.Windows.Forms;

namespace YTPlayer.Forms
{
    // ButtonBase normally sets DefaultImeMode to Disable. WinForms checks the
    // virtual default when focus changes, even if the instance mode was set.
    internal sealed class SearchButton : Button
    {
        protected override ImeMode DefaultImeMode => ImeMode.NoControl;
    }

    internal sealed class SearchTypeComboBox : ComboBox
    {
        internal static string DisplayName(string key) => key switch
        {
            "歌曲" => L.T("Song"),
            "歌单" => L.T("Playlist"),
            "专辑" => L.T("Album"),
            "歌手" => L.T("Artist"),
            "播客" => L.T("Podcast"),
            "混合" => L.T("Mixed"),
            _ => key
        };

        internal void RefreshLanguage() => RefreshItems();

        protected override void OnFormat(ListControlConvertEventArgs e)
        {
            // Search keys are stored in playback sources and navigation history.
            // The displayed label may change while SelectedItem remains stable.
            if (e.ListItem is string key) e.Value = DisplayName(key);
            base.OnFormat(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // A DropDownList has no edit selection. Some WinForms runtimes still
            // use CB_GETEDITSEL on Ctrl+A, then pass an undefined start to Select.
            if (DropDownStyle == ComboBoxStyle.DropDownList && keyData == (Keys.Control | Keys.A))
                return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
