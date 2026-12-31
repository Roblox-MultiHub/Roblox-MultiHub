// COM layout based on Markus Scholtes' VirtualDesktop 1.21, VirtualDesktop11-24H2.cs
// https://github.com/MScholtes/VirtualDesktop (MIT, see bundled license).
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RobloxMultiHub
{
    // One shell connection per arrangement. Use and dispose on the same thread.
    internal sealed class WindowsDesktops : IDesktopService, IDisposable
    {
        private IShellServices shell;
        private IDesktopManager manager;
        private IViewCollection views;
        private IWindowDesktopLookup lookup;

        public WindowsDesktops()
        {
            // This private COM interface changed slot order without changing its IID.
            // A failed cast alone cannot protect against a call into the wrong slot.
            const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            int build = Convert.ToInt32(Registry.GetValue(key, "CurrentBuildNumber", 0));
            int revision = Convert.ToInt32(Registry.GetValue(key, "UBR", 0));
            if (!((build == 26100 && revision >= 2605) || build == 26200 || build == 26300))
                throw new PlatformNotSupportedException("Virtual desktop layout does not support Windows build "
                    + build + "." + revision + ". Use the regular layout instead.");

            try
            {
                shell = (IShellServices)Activate("C2F03A33-21F5-47FA-B4BB-156362A2F239");
                Guid service = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
                Guid managerId = typeof(IDesktopManager).GUID;
                manager = (IDesktopManager)shell.QueryService(ref service, ref managerId);
                Guid collectionId = typeof(IViewCollection).GUID;
                views = (IViewCollection)shell.QueryService(ref collectionId, ref collectionId);
                lookup = (IWindowDesktopLookup)Activate("AA509086-5CA9-4C25-8F95-589D3C07B48A");
                if (manager == null || views == null || lookup == null)
                    throw new InvalidOperationException("Missing desktop service.");
            }
            catch (Exception e)
            {
                Dispose();
                throw new InvalidOperationException("Cannot connect to Windows Explorer's virtual desktops on "
                    + build + "." + revision + ". " + e.Message, e);
            }
        }

        private static object Activate(string classId)
        {
            return Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(classId), true));
        }

        public List<Guid> GetIds()
        {
            CheckOpen();
            var ids = new List<Guid>();
            IObjectArray desktops;
            manager.GetDesktops(out desktops);
            try
            {
                int count = desktops.GetCount();
                if (count < 1 || count != manager.GetCount())
                    throw new InvalidOperationException("The Windows desktop list changed. Try Arrange now again.");
                Guid iid = typeof(IDesktop).GUID;
                for (int i = 0; i < count; ++i)
                {
                    IDesktop item;
                    desktops.GetAt(i, ref iid, out item);
                    try { ids.Add(item.GetId()); }
                    finally { Release(item); }
                }
            }
            finally { Release(desktops); }
            return ids;
        }

        public Guid Create()
        {
            CheckOpen();
            IDesktop desktop = manager.CreateDesktop();
            if (desktop == null) throw new InvalidOperationException("Windows did not return a new desktop.");
            try { return desktop.GetId(); }
            finally { Release(desktop); }
        }

        public Guid DesktopOf(IntPtr hwnd)
        {
            CheckOpen();
            if (hwnd == IntPtr.Zero) throw new ArgumentException("Missing window handle.", "hwnd");
            return lookup.GetWindowDesktopId(hwnd);
        }

        public void Move(IntPtr hwnd, Guid id)
        {
            CheckOpen();
            if (hwnd == IntPtr.Zero) throw new ArgumentException("Missing window handle.", "hwnd");
            if (id == Guid.Empty) throw new ArgumentException("Missing desktop ID.", "id");
            IDesktop desktop = manager.FindDesktop(ref id);
            try
            {
                if (desktop == null || desktop.GetId() != id)
                    throw new InvalidOperationException("The target Windows desktop is no longer available.");
                // Pass the exact IApplicationView pointer back to the shell. No methods
                // on the view are needed to move a window belonging to another process.
                IntPtr view;
                views.GetViewForHwnd(hwnd, out view);
                if (view == IntPtr.Zero) throw new InvalidOperationException("Window is not ready in Task View.");
                try { manager.MoveViewToDesktop(view, desktop); }
                finally { Marshal.Release(view); }
            }
            finally { Release(desktop); }
        }

        private void CheckOpen()
        {
            if (manager == null) throw new ObjectDisposedException("WindowsDesktops");
        }

        private static void Release(object value)
        {
            if (value != null) Marshal.ReleaseComObject(value);
        }

        public void Dispose()
        {
            Release(lookup); lookup = null;
            Release(views); views = null;
            Release(manager); manager = null;
            Release(shell); shell = null;
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellServices
        {
            [return: MarshalAs(UnmanagedType.IUnknown)]
            object QueryService(ref Guid service, ref Guid iid);
        }

        [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IWindowDesktopLookup
        {
            void Reserved1();
            Guid GetWindowDesktopId(IntPtr hwnd);
        }

        [ComImport, Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IViewCollection
        {
            void Reserved1();
            void Reserved2();
            void Reserved3();
            void GetViewForHwnd(IntPtr hwnd, out IntPtr view);
        }

        [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IObjectArray
        {
            int GetCount();
            void GetAt(int index, ref Guid iid, out IDesktop desktop);
        }

        [ComImport, Guid("3F07F4BE-B107-441A-AF0F-39D82529072C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDesktop
        {
            void Reserved1();
            Guid GetId();
        }

        [ComImport, Guid("53F5CA0B-158F-4124-900C-057158060B27"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDesktopManager
        {
            int GetCount();
            void MoveViewToDesktop(IntPtr view, IDesktop desktop);
            void Reserved3();
            void Reserved4();
            void GetDesktops(out IObjectArray desktops);
            void Reserved6();
            void Reserved7();
            void Reserved8(); // Extra foreground-view slot in the 24H2+ ABI.
            IDesktop CreateDesktop();
            void Reserved10();
            void Reserved11();
            IDesktop FindDesktop(ref Guid id);
        }
    }
}
