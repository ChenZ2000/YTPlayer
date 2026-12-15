using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Forms.Automation;

namespace YTPlayer.Utils
{
    internal static class AccessibilityAnnouncement
    {
        // Changing a label's Text or AccessibleName publishes UIA_NamePropertyId
        // independently of the Notification event. Keep the source stable when
        // UIA succeeds. A live label is a fallback, never a simultaneous channel.
        internal static bool TryNotify(Control source, string text, AutomationNotificationProcessing processing)
        {
            if (source.IsDisposed || !source.IsHandleCreated || string.IsNullOrWhiteSpace(text)) return false;
            try
            {
                return source.AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.Other, processing, text);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException or EntryPointNotFoundException)
            {
                return false;
            }
        }

        internal static void Raise(Label source, string text, AutomationNotificationProcessing processing)
        {
            if (TryNotify(source, text, processing) || source.IsDisposed) return;
            source.LiveSetting = processing == AutomationNotificationProcessing.ImportantMostRecent
                ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite;
            source.AccessibleName = null;
            source.Text = text;
        }
    }
}
