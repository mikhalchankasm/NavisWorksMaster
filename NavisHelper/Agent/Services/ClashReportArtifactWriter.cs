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
        public static void WriteBcf(ClashGenerateReportResponse response, ClashGenerateReportResponse fileResponse, Func<bool> shouldStop)
        {
            if (string.IsNullOrEmpty(response.BcfPath))
                return;

            try
            {
                if (shouldStop())
                    throw new OperationCanceledException();
                if (!ClashReportBcfExport.TryWrite(fileResponse, response.BcfPath,
                    Environment.UserName, DateTimeOffset.Now, path =>
                    {
                        if (shouldStop())
                            throw new OperationCanceledException();
                        return ConvertToPng(path);
                    }, out var warnings))
                {
                    response.BcfPath = fileResponse.BcfPath = string.Empty;
                }
                response.Warnings.AddRange(warnings);
                if (!ReferenceEquals(response.Warnings, fileResponse.Warnings))
                    fileResponse.Warnings.AddRange(warnings);
            }
            catch (OperationCanceledException)
            {
                response.BcfPath = fileResponse.BcfPath = string.Empty;
                const string warning = "BCF archive skipped because the report was cancelled; partial report files are preserved.";
                response.Warnings.Add(warning);
                if (!ReferenceEquals(response.Warnings, fileResponse.Warnings))
                    fileResponse.Warnings.Add(warning);
            }
        }

        public static void WriteArtifacts(
            ClashGenerateReportResponse response,
            ClashGenerateReportResponse fileResponse,
            string reportHtml,
            JsonSerializerSettings jsonSettings)
        {
            if (response == null || fileResponse == null)
                return;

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
            // report.bcf is BCF 2.1, whose snapshots are PNG (#824): a JPEG screenshot is re-encoded,
            // while the JPEG in images\ stays as it is.
            var bytes = File.ReadAllBytes(path);
            var isPng = bytes.Take(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            using (var input = new MemoryStream(bytes, false))
            using (var image = Image.FromStream(input, false, true))
            {
                if (isPng) return bytes;
                using (var stream = new MemoryStream())
                {
                    image.Save(stream, ImageFormat.Png);
                    return stream.ToArray();
                }
            }
        }
    }
}
