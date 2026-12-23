using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ItemAppearanceRequest
    {
        public List<string> MatchHandles { get; set; } = new List<string>();
        public bool? UseSelection { get; set; }
        public int? MaxItems { get; set; }
    }

    public sealed class ItemAppearanceInfo
    {
        public string DisplayName { get; set; }
        public string Path { get; set; }
        public string OriginalColorHex { get; set; }
        public int OriginalTransparency { get; set; }
        public string CurrentColorHex { get; set; }
        public int CurrentTransparency { get; set; }
        public bool ColorOverridden { get; set; }
        public bool TransparencyOverridden { get; set; }
    }

    public sealed class ItemAppearanceResponse
    {
        public int ItemCount { get; set; }
        public int OverriddenItemCount { get; set; }
        public bool Truncated { get; set; }
        public List<ItemAppearanceInfo> Items { get; set; } = new List<ItemAppearanceInfo>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class ResetAppearanceRequest
    {
        public List<string> MatchHandles { get; set; } = new List<string>();
        public bool? UseSelection { get; set; }
        public bool? ResetAllPermanent { get; set; }
        public bool? ResetAllTemporary { get; set; }
        public bool? Apply { get; set; }
    }

    public sealed class ResetAppearanceResponse
    {
        public bool Apply { get; set; }
        public bool ResetAllTemporary { get; set; }
        public bool ResetAllPermanent { get; set; }
        public bool PermanentResetApplied { get; set; }
        public bool TemporaryResetApplied { get; set; }
        public int TargetItemCount { get; set; }
        public int? ItemCount { get; set; }
        public int? OverriddenItemCount { get; set; }
        public int ResetItemCount { get; set; }
        public string Message { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class ItemAppearanceRules
    {
        public static string TemporaryTargetError(IList<string> handles, bool? useSelection)
        {
            return useSelection == true || (handles != null && handles.Count > 0)
                ? "resetAllTemporary applies to the entire document. Omit matchHandles and useSelection."
                : null;
        }

        public static string PermanentTargetError(IList<string> handles, bool? useSelection, bool? temporary)
        {
            return temporary == true || useSelection == true || (handles != null && handles.Count > 0)
                ? "resetAllPermanent applies to the entire document. Omit resetAllTemporary, matchHandles and useSelection."
                : null;
        }

        public static ResetAppearanceResponse ResetPermanent(ResetAppearanceRequest request, bool hasActiveIsolation,
            Action checkpoint, Action resetAll)
        {
            if (request?.ResetAllPermanent != true)
                throw new ArgumentException("Permanent document reset requires resetAllPermanent=true.");
            var error = PermanentTargetError(request.MatchHandles, request.UseSelection, request.ResetAllTemporary);
            if (error != null)
                throw new ArgumentException(error);

            var response = new ResetAppearanceResponse
            {
                Apply = request.Apply == true,
                ResetAllPermanent = true,
                Message = "Dry-run only. No permanent materials changed."
            };
            response.Warnings.Add("This removes permanent colour and transparency overrides across the entire document. Temporary effects may still be visible.");
            if (hasActiveIsolation)
            {
                const string blocked = "Permanent document reset is blocked during MCP clash isolation. Finish it with clash_reset_isolation first.";
                if (response.Apply)
                    throw new InvalidOperationException(blocked);
                response.Warnings.Add(blocked);
            }
            if (!response.Apply)
                return response;

            checkpoint();
            resetAll();
            response.PermanentResetApplied = true;
            response.Message = "Permanent document material reset completed.";
            return response;
        }

        public static ResetAppearanceResponse ResetTemporary(ResetAppearanceRequest request, bool hasActiveIsolation,
            Action checkpoint, Action resetAll)
        {
            if (request?.ResetAllTemporary != true || request.ResetAllPermanent == true)
                throw new ArgumentException("Temporary reset requires resetAllTemporary=true and resetAllPermanent=false.");
            var error = TemporaryTargetError(request.MatchHandles, request.UseSelection);
            if (error != null)
                throw new ArgumentException(error);

            var response = new ResetAppearanceResponse
            {
                Apply = request.Apply == true,
                ResetAllTemporary = true,
                Message = "Dry-run only. No temporary materials changed.",
            };
            response.Warnings.Add("This reset clears temporary colours and transparency across the entire document, " +
                "including effects from saved viewpoints and other tools' previews. Reactivating a viewpoint can restore its effects.");
            if (hasActiveIsolation)
            {
                const string blocked = "Temporary reset is blocked during MCP clash isolation. Finish it with clash_reset_isolation first.";
                if (response.Apply)
                    throw new InvalidOperationException(blocked);
                response.Warnings.Add(blocked);
            }
            if (!response.Apply)
                return response;

            checkpoint();
            resetAll();
            response.TemporaryResetApplied = true;
            response.Message = "Temporary material reset completed. Permanent materials and saved viewpoints were left unchanged.";
            return response;
        }

        public static ResetAppearanceResponse PrepareReset<T>(IEnumerable<T> targets, bool apply,
            Func<T, IEnumerable<T>> expandGeometry, Func<T, bool> isOverridden, Action checkpoint, out List<T> geometry)
        {
            geometry = new List<T>();
            var explicitTargets = new HashSet<T>();
            foreach (var target in targets)
            {
                checkpoint();
                explicitTargets.Add(target);
            }
            var response = new ResetAppearanceResponse
            {
                Apply = apply, TargetItemCount = explicitTargets.Count,
                Message = "Reset appearance dry-run; only explicit targets resolved; geometry and override counts are unknown.",
            };
            if (!apply)
                return response;
            var seen = new HashSet<T>();
            var overridden = 0;
            foreach (var target in explicitTargets)
            {
                checkpoint();
                foreach (var item in expandGeometry(target))
                {
                    checkpoint();
                    if (!seen.Add(item)) continue;
                    geometry.Add(item);
                    if (isOverridden(item)) overridden++;
                    checkpoint();
                }
            }
            checkpoint();
            response.ItemCount = geometry.Count;
            response.OverriddenItemCount = overridden;
            return response;
        }

        public static int ToPercent(double transparency)
        {
            return (int)Math.Round(Math.Max(0, Math.Min(1, transparency)) * 100, MidpointRounding.AwayFromZero);
        }

        public static string ToHex(double r, double g, double b)
        {
            return "#" + ColorByte(r) + ColorByte(g) + ColorByte(b);
        }

        public static bool ColorDiffers(string a, string b)
        {
            return !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        public static string DescribeTargetError(IList<string> handles, bool? useSelection)
        {
            var hasHandles = handles != null && handles.Any(handle => !string.IsNullOrWhiteSpace(handle));
            if (hasHandles && useSelection == true)
                return "Pass matchHandles or useSelection=true, not both.";
            if (!hasHandles && useSelection != true)
                return "Pass matchHandles or useSelection=true.";
            return null;
        }

        public static int ClampMaxItems(int? value)
        {
            return Math.Max(1, Math.Min(500, value ?? 50));
        }

        private static string ColorByte(double value)
        {
            return ((int)Math.Round(Math.Max(0, Math.Min(1, value)) * 255, MidpointRounding.AwayFromZero))
                .ToString("X2", CultureInfo.InvariantCulture);
        }
    }
}
