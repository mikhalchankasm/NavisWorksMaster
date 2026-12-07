using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using NavisHelper.Core;
using NavisHelper.Core.Localization;

namespace NavisHelper.WPF
{
    internal sealed class ClashBcfImportWorkflow
    {
        private readonly Func<bool> _beginLocalRefresh;
        private readonly Action<string, Brush, object[]> _scheduleLocalRefresh;
        private readonly Action _cancelLocalRefresh;

        internal ClashBcfImportWorkflow(
            Func<bool> beginLocalRefresh,
            Action<string, Brush, object[]> scheduleLocalRefresh,
            Action cancelLocalRefresh)
        {
            _beginLocalRefresh = beginLocalRefresh;
            _scheduleLocalRefresh = scheduleLocalRefresh;
            _cancelLocalRefresh = cancelLocalRefresh;
        }

        internal void ImportBcfToSavedViewpoints()
        {
            var ownsLocalRefresh = false;
            try
            {
                var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
                if (document == null || document.IsClear)
                {
                    MessageBox.Show(UiLocalizationService.Current.GetString("Panel_Common_NoActiveDocument"),
                        UiLocalizationService.Current.GetString("Panel_Clash_BcfImport_Title"));
                    return;
                }

                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = UiLocalizationService.Current.GetString("Panel_Clash_BcfImport_Title"),
                    Filter = UiLocalizationService.Current.GetString("Panel_Clash_BcfImport_FileFilter")
                };
                if (dialog.ShowDialog() != true) return;

                var folderPath = "BCF " + Path.GetFileNameWithoutExtension(dialog.FileName);
                var service = new DocumentCommandService();
                var preview = service.SavedViewpointsImport(document, new SavedViewpointsImportRequest
                {
                    InputPath = dialog.FileName,
                    TargetFolderPath = folderPath,
                    Apply = false,
                    UpdateClashStatus = true
                });
                if (!string.Equals(preview.Format, "bcf", StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(UiLocalizationService.Current.GetString("Panel_Clash_BcfImport_NotBcf"),
                        UiLocalizationService.Current.GetString("Panel_Clash_BcfImport_Title"));
                    return;
                }
                var answer = MessageBox.Show(
                    UiLocalizationService.Current.Format("Panel_Clash_BcfImport_Summary_Format",
                        preview.BcfTopicCount, preview.ParsedViewpointCount, preview.UpdatedClashStatusCount,
                        preview.UnmatchedClashStatusCount, preview.Warnings.Count),
                    UiLocalizationService.Current.GetString("Panel_Clash_BcfImport_Title"),
                    MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                if (answer != MessageBoxResult.Yes && answer != MessageBoxResult.No)
                    return;

                if (!_beginLocalRefresh())
                    return;
                ownsLocalRefresh = true;
                var imported = service.SavedViewpointsImport(document, new SavedViewpointsImportRequest
                {
                    InputPath = dialog.FileName,
                    TargetFolderPath = folderPath,
                    Apply = true,
                    UpdateClashStatus = (answer == MessageBoxResult.Yes)
                });
                foreach (var warning in imported.Warnings)
                    Logger.Warn(warning, "ClashBcfImport");
                _scheduleLocalRefresh("Panel_Clash_BcfImport_Done_Format",
                    imported.Warnings.Count > 0 ? Brushes.Orange : Brushes.DarkGreen,
                    new object[] { imported.ImportedViewpointCount, imported.UpdatedClashStatusCount, folderPath, imported.Warnings.Count });
            }
            catch (Exception ex)
            {
                if (ownsLocalRefresh)
                    _cancelLocalRefresh();
                MessageBox.Show(
                    UiLocalizationService.Current.Format("Panel_Common_Error_Format", ex.Message),
                    UiLocalizationService.Current.GetString("Panel_Clash_BcfImport_Title"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
