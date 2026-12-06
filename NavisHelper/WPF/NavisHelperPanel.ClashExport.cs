using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;

using NavisHelper.Agent.Services;
using NavisHelper.Core;
using NavisHelper.Core.Localization;

namespace NavisHelper.WPF
{
    public partial class NavisHelperPanel
    {
        private void ExportSelectedClashesToBcf()
        {
            try
            {
                var rows = GetSelectedClashResultRows();
                var results = rows.SelectMany(row => row.Results ?? new[] { row.Result }.ToList())
                    .Where(result => result != null).ToList();
                if (results.Count == 0)
                {
                    MessageBox.Show(
                        PanelUi("Panel_Clash_Bcf_SelectResult"),
                        PanelUi("Panel_Clash_Bcf_Title"));
                    return;
                }

                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = PanelUi("Panel_Clash_Bcf_SaveTitle"),
                    Filter = PanelUi("Panel_Clash_Bcf_FileFilter"),
                    FileName = rows.Count == 1 ? $"{SanitizeFileName(rows[0].Name)}.bcf" : "clashes.bcf",
                    DefaultExt = ".bcf"
                };
                if (dlg.ShowDialog() != true) return;

                var exported = ClashPanelBcfExportService.Export(Autodesk.Navisworks.Api.Application.ActiveDocument, results, dlg.FileName);
                foreach (var warning in exported.Warnings)
                    Logger.Warn(warning, "ClashBcfExport");
                if (exported.Warnings.Count > 0)
                {
                    SetGlobalStatusResource("Panel_Clash_Bcf_ExportedWarnings_Format", Brushes.Orange,
                        dlg.FileName, exported.TopicCount, exported.Warnings.Count);
                }
                else
                {
                    SetGlobalStatusResource("Panel_Clash_Bcf_ExportedCount_Format", Brushes.DarkGreen, dlg.FileName, exported.TopicCount);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    UiLocalizationService.Current.Format("Panel_Common_Error_Format", ex.Message),
                    PanelUi("Panel_Clash_Bcf_Title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }
}
