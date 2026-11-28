using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using QuickLook.Plugin.TreeExplorer.Interop;

namespace QuickLook.Plugin.TreeExplorer.Services
{
    /// <summary>
    /// Exibe o MENU DE CONTEXTO NATIVO do Windows (IContextMenu) para um ou mais itens:
    /// Enviar para, Abrir com, 7-Zip, Git, Compartilhar, extensoes de terceiros... tudo que o Explorer oferece.
    /// Alguns verbos (copiar, recortar, colar, excluir, renomear) podem ser interceptados pelo plugin
    /// para manter a arvore sincronizada.
    /// </summary>
    internal static class ShellContextMenu
    {
        private const uint CMF_NORMAL = 0x0;
        private const uint CMF_CANRENAME = 0x10;
        private const uint CMF_EXTENDEDVERBS = 0x100;

        private const uint TPM_RIGHTBUTTON = 0x2;
        private const uint TPM_RETURNCMD = 0x100;

        private const int WM_INITMENUPOPUP = 0x117;
        private const int WM_DRAWITEM = 0x2B;
        private const int WM_MEASUREITEM = 0x2C;
        private const int WM_MENUCHAR = 0x120;

        private const int CMIC_MASK_UNICODE = 0x4000;
        private const int CMIC_MASK_PTINVOKE = 0x20000000;

        private const uint IdFirst = 1;
        private const uint IdLast = 0x7FFF;

        // ------------------------------------------------------------------ COM

        [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellFolder
        {
            [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName, ref uint pchEaten, out IntPtr ppidl, ref uint pdwAttributes);
            [PreserveSig] int EnumObjects(IntPtr hwnd, int grfFlags, out IntPtr ppenumIDList);
            [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
            [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] apidl, ref uint rgfInOut);
            [PreserveSig] int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[] apidl, ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
            [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint uFlags, IntPtr pName);
            [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string pszName, uint uFlags, out IntPtr ppidlOut);
        }

        [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
            [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
        }

        [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu2
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
            [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
            [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        }

        [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu3
        {
            [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
            [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
            [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
            [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
            [PreserveSig] int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr plResult);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CMINVOKECOMMANDINFOEX
        {
            public int cbSize;
            public int fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            public IntPtr lpParameters;
            public IntPtr lpDirectory;
            public int nShow;
            public int dwHotKey;
            public IntPtr hIcon;
            public IntPtr lpTitle;
            public IntPtr lpVerbW;
            public IntPtr lpParametersW;
            public IntPtr lpDirectoryW;
            public IntPtr lpTitleW;
            public Native.POINT ptInvoke;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

        [DllImport("shell32.dll")]
        private static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr ppidlLast);

        [DllImport("user32.dll")]
        private static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll")]
        private static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll")]
        private static extern int TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        // ------------------------------------------------------------------ API

        /// <summary>
        /// Mostra o menu nativo. Todos os caminhos devem estar na MESMA pasta.
        /// <paramref name="intercept"/> recebe o verbo escolhido ("copy", "cut", "delete"...) e devolve true
        /// se o plugin tratou o comando (nesse caso o shell nao o executa).
        /// </summary>
        public static bool Show(Window owner, IList<string> paths, int x, int y, bool extended, Func<string, bool> intercept)
        {
            if (owner == null || paths == null || paths.Count == 0)
                return false;

            IntPtr hwnd = new WindowInteropHelper(owner).Handle;
            var pidls = new List<IntPtr>();
            var children = new IntPtr[paths.Count];
            IShellFolder parent = null;
            object cmObj = null;
            IntPtr hMenu = IntPtr.Zero;
            HwndSource source = HwndSource.FromHwnd(hwnd);
            HwndSourceHook hook = null;

            try
            {
                Guid iidFolder = typeof(IShellFolder).GUID;

                for (int i = 0; i < paths.Count; i++)
                {
                    IntPtr pidl;
                    uint attrs;
                    if (SHParseDisplayName(paths[i], IntPtr.Zero, out pidl, 0, out attrs) != 0 || pidl == IntPtr.Zero)
                        return false;
                    pidls.Add(pidl);

                    IntPtr pFolder;
                    IntPtr last;
                    if (SHBindToParent(pidl, ref iidFolder, out pFolder, out last) != 0)
                        return false;

                    if (i == 0)
                        parent = (IShellFolder)Marshal.GetObjectForIUnknown(pFolder);
                    Marshal.Release(pFolder);
                    children[i] = last;
                }

                Guid iidMenu = typeof(IContextMenu).GUID;
                IntPtr pcm;
                if (parent.GetUIObjectOf(hwnd, (uint)children.Length, children, ref iidMenu, IntPtr.Zero, out pcm) != 0 || pcm == IntPtr.Zero)
                    return false;

                cmObj = Marshal.GetObjectForIUnknown(pcm);
                Marshal.Release(pcm);

                var cm = (IContextMenu)cmObj;
                var cm2 = cmObj as IContextMenu2;
                var cm3 = cmObj as IContextMenu3;

                hMenu = CreatePopupMenu();
                uint flags = CMF_NORMAL | CMF_CANRENAME | (extended ? CMF_EXTENDEDVERBS : 0);
                if (cm.QueryContextMenu(hMenu, 0, IdFirst, IdLast, flags) < 0)
                    return false;

                hook = (IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (msg != WM_INITMENUPOPUP && msg != WM_DRAWITEM && msg != WM_MEASUREITEM && msg != WM_MENUCHAR)
                        return IntPtr.Zero;

                    try
                    {
                        if (cm3 != null)
                        {
                            IntPtr result;
                            if (cm3.HandleMenuMsg2((uint)msg, wParam, lParam, out result) == 0)
                            {
                                handled = true;
                                return result;
                            }
                        }
                        else if (cm2 != null && msg != WM_MENUCHAR)
                        {
                            if (cm2.HandleMenuMsg((uint)msg, wParam, lParam) == 0)
                            {
                                handled = true;
                                return IntPtr.Zero;
                            }
                        }
                    }
                    catch
                    {
                        // ignorado: o menu continua funcionando sem owner-draw
                    }
                    return IntPtr.Zero;
                };
                if (source != null)
                    source.AddHook(hook);

                SetForegroundWindow(hwnd);
                int cmd = TrackPopupMenuEx(hMenu, TPM_RETURNCMD | TPM_RIGHTBUTTON, x, y, hwnd, IntPtr.Zero);

                if (source != null)
                {
                    source.RemoveHook(hook);
                    hook = null;
                }

                if (cmd <= 0)
                    return true;

                int index = cmd - (int)IdFirst;
                string verb = GetVerb(cm, index);
                if (!string.IsNullOrEmpty(verb) && intercept != null && intercept(verb))
                    return true;

                var info = new CMINVOKECOMMANDINFOEX
                {
                    cbSize = Marshal.SizeOf(typeof(CMINVOKECOMMANDINFOEX)),
                    fMask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE,
                    hwnd = hwnd,
                    lpVerb = (IntPtr)index,
                    lpVerbW = (IntPtr)index,
                    nShow = 1, // SW_SHOWNORMAL
                    ptInvoke = new Native.POINT { X = x, Y = y }
                };
                cm.InvokeCommand(ref info);
                return true;
            }
            finally
            {
                if (source != null && hook != null)
                    source.RemoveHook(hook);
                if (hMenu != IntPtr.Zero)
                    DestroyMenu(hMenu);
                if (cmObj != null)
                    Marshal.ReleaseComObject(cmObj);
                if (parent != null)
                    Marshal.ReleaseComObject(parent);
                foreach (IntPtr p in pidls)
                    Marshal.FreeCoTaskMem(p);
            }
        }

        private static string GetVerb(IContextMenu cm, int index)
        {
            IntPtr buf = Marshal.AllocHGlobal(1024);
            try
            {
                Marshal.WriteInt16(buf, 0, 0);
                if (cm.GetCommandString((UIntPtr)(uint)index, 4 /* GCS_VERBW */, IntPtr.Zero, buf, 256) == 0)
                    return Marshal.PtrToStringUni(buf);

                Marshal.WriteByte(buf, 0, 0);
                if (cm.GetCommandString((UIntPtr)(uint)index, 0 /* GCS_VERBA */, IntPtr.Zero, buf, 256) == 0)
                    return Marshal.PtrToStringAnsi(buf);
            }
            catch
            {
                // ignorado
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
            return null;
        }
    }
}
