using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Accessibility;

namespace YTPlayer.Utils
{
    internal static class AccessibilityPropertyService
    {
        private const uint ObjIdClient = 0xFFFFFFFC;
        private static readonly Guid NamePropertyId = new Guid("608D3DF8-8128-4AA7-A428-F55E49267291");
        private static readonly Guid RolePropertyId = new Guid("CB905FF2-7BD1-4C05-B3C8-E6C2413642D2");
        // An STA's RCW is disconnected when its message loop and COM apartment
        // shut down. A later UI thread must acquire its own service.
        [ThreadStatic] private static INativeAccPropServices? _service;
        private static INativeAccPropServices Service =>
            _service ??= (INativeAccPropServices)(object)new CAccPropServicesClass();

        // The Accessibility interop assembly exposes the remoting wire type
        // _RemotableHandle by ref. The local oleacc.h vtable takes an HWND by
        // value. In particular, hInproc and hRemote are overlapping union fields.
        // Retain the unused slots to keep the native method order.
        [ComImport, Guid("6e26e776-04f0-495d-80e4-3330352e3169"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface INativeAccPropServices
        {
            void SetPropValue();
            void SetPropServer();
            void ClearProps();
            void SetHwndProp(nint hwnd, uint objectId, uint childId, Guid propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
            void SetHwndPropStr(nint hwnd, uint objectId, uint childId, Guid propertyId, [MarshalAs(UnmanagedType.LPWStr)] string value);
            void SetHwndPropServer();
            void ClearHwndProps(nint hwnd, uint objectId, uint childId, [In] Guid[] propertyIds, int count);
        }

        public static void TrySetListItemName(IntPtr hwnd, int itemIndex, string name) =>
            TrySetListItemProperties(hwnd, itemIndex, name, role: null);

        public static void TrySetListItemProperties(IntPtr hwnd, int itemIndex, string name, int? role)
        {
            if (itemIndex >= 0 && name != null)
                TrySetProperties(hwnd, (uint)itemIndex + 1, name, role);
        }

        public static void TrySetTreeItemName(IntPtr hwnd, IntPtr itemHandle, string name) =>
            TrySetTreeItemProperties(hwnd, itemHandle, name, role: null);

        public static void TrySetTreeItemNameByChildId(IntPtr hwnd, int childId, string name) =>
            TrySetTreeItemPropertiesByChildId(hwnd, childId, name, role: null);

        public static void TrySetTreeItemProperties(IntPtr hwnd, IntPtr itemHandle, string name, int? role)
        {
            if (itemHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(name))
                TrySetProperties(hwnd, unchecked((uint)itemHandle.ToInt64()), name, role);
        }

        public static void TrySetTreeItemPropertiesByChildId(IntPtr hwnd, int childId, string name, int? role)
        {
            if (childId > 0 && !string.IsNullOrWhiteSpace(name))
                TrySetProperties(hwnd, (uint)childId, name, role);
        }

        public static void TrySetControlRole(IntPtr hwnd, AccessibleRole role) =>
            TrySetProperties(hwnd, 0, null, (int)role);

        // The simple native status bar has one pane (MSAA child ID 1).
        // Updating its queryable name does not raise a second speech event.
        internal static bool TrySetStatusBarText(IntPtr hwnd, string text) =>
            TrySetProperties(hwnd, 1, text, null);

        private static bool TrySetProperties(IntPtr hwnd, uint childId, string? name, int? role)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                var service = Service;
                if (name != null) service.SetHwndPropStr(hwnd, ObjIdClient, childId, NamePropertyId, name);
                if (role.HasValue) service.SetHwndProp(hwnd, ObjIdClient, childId, RolePropertyId, role.Value);
                return true;
            }
            catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidCastException)
            {
                _service = null;
                return false;
            }
        }

        internal static void ClearItemProperties(IntPtr hwnd, int index)
        {
            if (hwnd == IntPtr.Zero || index < 0) return;
            try
            {
                var ids = new[] { NamePropertyId, RolePropertyId };
                Service.ClearHwndProps(hwnd, ObjIdClient, (uint)index + 1, ids, ids.Length);
            }
            catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidCastException)
            {
                _service = null;
            }
        }
    }
}
