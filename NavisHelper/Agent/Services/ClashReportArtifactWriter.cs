using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using NavisHelper.Agent.Contracts;
using Newtonsoft.Json;

namespace NavisHelper.Agent.Services
{
    internal static class ClashReportArtifactWriter
    {
        public static void WriteArtifacts(
            ClashGenerateReportResponse response,
            ClashGenerateReportResponse fileResponse,
            string reportHtml,
            JsonSerializerSettings jsonSettings)
        {
            if (response == null || fileResponse == null)
                return;

            if (!string.IsNullOrEmpty(response.BcfPath))
            {
                if (!ClashReportBcfExport.TryWrite(fileResponse, response.BcfPath,
                    Environment.UserName, DateTimeOffset.Now, ConvertToPng, out var warnings))
                {
                    response.BcfPath = string.Empty;
                    fileResponse.BcfPath = string.Empty;
                }
                response.Warnings.AddRange(warnings);
                if (!ReferenceEquals(response.Warnings, fileResponse.Warnings))
                    fileResponse.Warnings.AddRange(warnings);
            }
            File.WriteAllText(response.ManifestPath, JsonConvert.SerializeObject(fileResponse, jsonSettings), Encoding.UTF8);
            File.WriteAllText(response.ClashBoxesPath, JsonConvert.SerializeObject(fileResponse.Items.Select(item => new
            {
                item.Index,
                item.TestName,
                item.ResultName,
                item.ClashPoint,
                item.ClashBox,
                item.ItemBoundsOverlapMm,
                item.ItemBoundsOverlapReason,
                item.BoxOffsetMm,
                item.BoxMode,
                item.ClusterIndex,
                item.ClusterId,
                item.ClusterName,
                item.ViewpointPath,
                item.TopViewScreenshotPath,
                item.FullBoxTransparencyItemCount,
            }), jsonSettings), Encoding.UTF8);
            File.WriteAllText(response.ReportPath, reportHtml ?? string.Empty, Encoding.UTF8);
        }

        private static byte[] ConvertToPng(string path)
        {
            var extension = Path.GetExtension(path);
            if (string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase))
            {
                using (var image = Image.FromFile(path))
                    return File.ReadAllBytes(path);
            }
            using (var image = Image.FromFile(path))
            using (var stream = new MemoryStream())
            {
                image.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }
        }
    }
}
