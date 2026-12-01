using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace OllyWin
{
    /// <summary>A desktop icon's grab box in screen pixels (y down).</summary>
    internal struct IconBox
    {
        public string Id;
        public int Left, Top, Right, Bottom;
    }

    /// <summary>
    /// Reads where the desktop icons are, using the documented Shell interfaces
    /// (IShellWindows → IShellBrowser → IShellView → IFolderView), the same way
    /// Explorer automation does. Runs on its own STA thread every few seconds and
    /// never throws: if anything fails, Olly simply has no icons to grab.
    /// </summary>
    internal sealed class DesktopIconReader : IDisposable
    {
        private readonly SynchronizationContext ui;
        private readonly Action<List<IconBox>> onResult;
        private readonly Thread thread;
        private volatile bool running = true;
        private volatile bool enabled = true;
        private readonly AutoResetEvent wake = new AutoResetEvent(false);

        public DesktopIconReader(SynchronizationContext ui, Action<List<IconBox>> onResult)
        {
            this.ui = ui;
            this.onResult = onResult;
            thread = new Thread(Loop) { IsBackground = true, Name = "Olly desktop icons" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public bool Enabled
        {
            get => enabled;
            set { enabled = value; wake.Set(); }
        }

        public void RefreshNow() => wake.Set();

        private void Loop()
        {
            while (running)
            {
                List<IconBox> icons = enabled ? TryRead() : new List<IconBox>();
                if (!running) break;
                try { ui.Post(_ => onResult(icons), null); } catch { /* UI gone */ }
                wake.WaitOne(TimeSpan.FromSeconds(4));
            }
        }

        public void Dispose()
        {
            running = false;
            wake.Set();
        }

        // ---------------- COM plumbing ----------------

        private static readonly Guid CLSID_ShellWindows = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
        private static readonly Guid SID_STopLevelBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
        private static readonly Guid IID_IShellBrowser = new Guid("000214E2-0000-0000-C000-000000000046");
        private const int CSIDL_DESKTOP = 0;
        private const int SWC_DESKTOP = 8;
        private const int SWFO_NEEDDISPATCH = 1;
        private const uint SVGIO_ALLVIEW = 2;

        private static List<IconBox> TryRead()
        {
            var result = new List<IconBox>();
            object shellWindowsObj = null, dispatch = null, browserObj = null;
            IShellView view = null;
            try
            {
                Type t = Type.GetTypeFromCLSID(CLSID_ShellWindows, false);
                if (t == null) return result;
                shellWindowsObj = Activator.CreateInstance(t);
                var shellWindows = (IShellWindows)shellWindowsObj;
                object loc = CSIDL_DESKTOP;
                object empty = null;
                dispatch = shellWindows.FindWindowSW(ref loc, ref empty, SWC_DESKTOP, out int _, SWFO_NEEDDISPATCH);
                if (dispatch == null) return result;

                var provider = (IServiceProvider)dispatch;
                Guid sid = SID_STopLevelBrowser, iid = IID_IShellBrowser;
                if (provider.QueryService(ref sid, ref iid, out browserObj) != 0 || browserObj == null) return result;
                var browser = (IShellBrowser)browserObj;
                if (browser.QueryActiveShellView(out view) != 0 || view == null) return result;
                if (view.GetWindow(out IntPtr viewHwnd) != 0) return result;
                var folderView = view as IFolderView;
                if (folderView == null) return result;

                var spacing = new Native.POINT(0, 0);
                if (folderView.GetSpacing(ref spacing) != 0 || spacing.X <= 0 || spacing.Y <= 0) spacing = new Native.POINT(76, 100);
                if (folderView.ItemCount(SVGIO_ALLVIEW, out int count) != 0) return result;
                count = Math.Min(count, 500);

                for (int i = 0; i < count; i++)
                {
                    if (folderView.Item(i, out IntPtr pidl) != 0 || pidl == IntPtr.Zero) continue;
                    try
                    {
                        if (folderView.GetItemPosition(pidl, out Native.POINT pos) != 0) continue;
                        Native.ClientToScreen(viewHwnd, ref pos);
                        // The position is the top-left of the icon's cell; the picture sits in the
                        // upper part, centered. Grab box ≈ the icon image.
                        result.Add(new IconBox
                        {
                            Id = i.ToString(),
                            Left = pos.X + (int)(spacing.X * 0.2),
                            Right = pos.X + (int)(spacing.X * 0.8),
                            Top = pos.Y + 2,
                            Bottom = pos.Y + (int)(spacing.Y * 0.55),
                        });
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(pidl);
                    }
                }
            }
            catch
            {
                result.Clear();
            }
            finally
            {
                Release(view);
                Release(browserObj);
                Release(dispatch);
                Release(shellWindowsObj);
            }
            return result;
        }

        private static void Release(object o)
        {
            try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { }
        }

        // IShellWindows (exdisp.idl). Only FindWindowSW is called; the methods before it
        // are declared so it lands on the right vtable slot.
        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IShellWindows
        {
            void _Count();
            void _Item();
            void _NewEnum();
            void _Register();
            void _RegisterPending();
            void _Revoke();
            void _OnNavigate();
            void _OnActivated();
            [return: MarshalAs(UnmanagedType.IDispatch)]
            object FindWindowSW(ref object pvarLoc, ref object pvarLocRoot, int swClass, out int phwnd, int swfwOptions);
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider
        {
            [PreserveSig]
            int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
        }

        // IShellBrowser : IOleWindow. QueryActiveShellView is the 13th method after IUnknown.
        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellBrowser
        {
            void _GetWindow();
            void _ContextSensitiveHelp();
            void _InsertMenusSB();
            void _SetMenuSB();
            void _RemoveMenusSB();
            void _SetStatusTextSB();
            void _EnableModelessSB();
            void _TranslateAcceleratorSB();
            void _BrowseObject();
            void _GetViewStateStream();
            void _GetControlWindow();
            void _SendControlMsg();
            [PreserveSig]
            int QueryActiveShellView(out IShellView ppshv);
        }

        // IShellView : IOleWindow. Only GetWindow (first method) is used.
        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellView
        {
            [PreserveSig]
            int GetWindow(out IntPtr phwnd);
        }

        [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFolderView
        {
            [PreserveSig] int GetCurrentViewMode(out uint pViewMode);
            [PreserveSig] int SetCurrentViewMode(uint viewMode);
            [PreserveSig] int GetFolder(ref Guid riid, out IntPtr ppv);
            [PreserveSig] int Item(int iItemIndex, out IntPtr ppidl);
            [PreserveSig] int ItemCount(uint uFlags, out int pcItems);
            [PreserveSig] int Items(uint uFlags, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetSelectionMarkedItem(out int piItem);
            [PreserveSig] int GetFocusedItem(out int piItem);
            [PreserveSig] int GetItemPosition(IntPtr pidl, out Native.POINT ppt);
            [PreserveSig] int GetSpacing(ref Native.POINT ppt);
        }
    }
}
