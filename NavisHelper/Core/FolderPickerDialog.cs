using System;
using System.Runtime.InteropServices;
using NavisHelper.Core.Localization;

namespace NavisHelper.Core
{
    /// <summary>
    /// Modern (Vista-style) folder picker that looks like the Open File dialog.
    /// </summary>
    public static class FolderPickerDialog
    {
        // HRESULT_FROM_WIN32(ERROR_CANCELLED): IFileDialog.Show returns it when the user closes the dialog.
        private const int ErrorCancelledHResult = unchecked((int)0x800704C7);

        public static string Show(string title = null, string initialPath = null)
        {
            if (string.IsNullOrEmpty(title))
                title = UiLocalizationService.Current.GetString("Panel_ChooseFolder");

            IFileOpenDialog dialog = null;
            var userAnswered = false;
            try
            {
                dialog = (IFileOpenDialog)new FileOpenDialog();
                dialog.SetOptions(FOS.FOS_PICKFOLDERS | FOS.FOS_FORCEFILESYSTEM | FOS.FOS_PATHMUSTEXIST);
                dialog.SetTitle(title);
                SetInitialFolder(dialog, initialPath);

                var hr = dialog.Show(IntPtr.Zero);
                if (hr == ErrorCancelledHResult)
                    return null;

                // Any other failure means the dialog did not open, so the catch below falls back to the legacy one.
                Marshal.ThrowExceptionForHR(hr);
                userAnswered = true;
                return ReadResultPath(dialog);
            }
            catch (Exception ex)
            {
                // Fall back to the legacy dialog only when the modern one could not be shown; once the user has
                // picked a folder, a second dialog would ask the same question twice.
                if (userAnswered)
                {
                    Logger.Warn("Folder picker failed after the dialog was shown: " + ex.Message, "FolderPickerDialog");
                    return null;
                }

                return ShowLegacy(title, initialPath);
            }
            finally
            {
                ReleaseComObject(dialog);
            }
        }

        private static void SetInitialFolder(IFileOpenDialog dialog, string initialPath)
        {
            if (string.IsNullOrEmpty(initialPath) || !System.IO.Directory.Exists(initialPath))
                return;

            IShellItem folder = null;
            try
            {
                SHCreateItemFromParsingName(initialPath, IntPtr.Zero, typeof(IShellItem).GUID, out folder);
                if (folder != null)
                    dialog.SetFolder(folder);
            }
            finally
            {
                ReleaseComObject(folder);
            }
        }

        private static string ReadResultPath(IFileOpenDialog dialog)
        {
            IShellItem item = null;
            try
            {
                dialog.GetResult(out item);
                item.GetDisplayName(SIGDN.SIGDN_FILESYSPATH, out string path);
                return path;
            }
            finally
            {
                ReleaseComObject(item);
            }
        }

        private static string ShowLegacy(string title, string initialPath)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = title })
            {
                if (!string.IsNullOrEmpty(initialPath))
                    dialog.SelectedPath = initialPath;
                return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
                    ? dialog.SelectedPath : null;
            }
        }

        private static void ReleaseComObject(object comObject)
        {
            if (comObject != null && Marshal.IsComObject(comObject))
                Marshal.ReleaseComObject(comObject);
        }

        #region COM Interop

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        private class FileOpenDialog { }

        [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig] int Show([In] IntPtr parent);
            void SetFileTypes();
            void SetFileTypeIndex([In] uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise();
            void Unadvise();
            void SetOptions([In] FOS fos);
            void GetOptions(out FOS pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([In, MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([In, MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
            void AddPlace(IShellItem psi, int alignment);
            void SetDefaultExtension([In, MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            void Close(int hr);
            void SetClientGuid([In] ref Guid guid);
            void ClearClientData();
            void SetFilter([MarshalAs(UnmanagedType.Interface)] IntPtr pFilter);
            void GetResults(out IntPtr ppenum);
            void GetSelectedItems(out IntPtr ppsai);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler();
            void GetParent();
            void GetDisplayName([In] SIGDN sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            void GetAttributes();
            void Compare();
        }

        [Flags]
        private enum FOS : uint
        {
            FOS_PICKFOLDERS = 0x00000020,
            FOS_FORCEFILESYSTEM = 0x00000040,
            FOS_PATHMUSTEXIST = 0x00000800,
        }

        private enum SIGDN : uint
        {
            SIGDN_FILESYSPATH = 0x80058000,
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(
            [In] string pszPath, [In] IntPtr pbc,
            [In, MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            [Out, MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

        #endregion
    }
}
