using System;

namespace NavisHelper.Agent.Services
{
    internal struct ExportCaptureOutcome
    {
        public readonly bool VisibilityCaptured;
        public readonly bool AppearanceCaptured;

        public ExportCaptureOutcome(bool visibilityCaptured, bool appearanceCaptured)
        {
            VisibilityCaptured = visibilityCaptured;
            AppearanceCaptured = appearanceCaptured;
        }
    }

    internal struct ExportRgbColor
    {
        public readonly double R;
        public readonly double G;
        public readonly double B;

        public ExportRgbColor(double r, double g, double b) { R = r; G = g; B = b; }
    }

    internal struct MaterialOverrideClassification
    {
        public bool KeepPermanentTransparency;
        public bool KeepTemporaryTransparency;
        public bool KeepPermanentColor;
        public bool KeepTemporaryColor;
        public bool DisposeOriginalColor;
        public bool DisposePermanentColor;
        public bool DisposeActiveColor;

        public bool KeepItem =>
            KeepPermanentTransparency || KeepTemporaryTransparency || KeepPermanentColor || KeepTemporaryColor;
    }

    internal sealed class SavedViewpointExportModelStateGate
    {
        public bool PlannedCaptureVisibility;
        public bool PlannedCaptureAppearance;
        public bool VisibilityCaptureAttempted;
        public bool AppearanceCaptureAttempted;
        public bool VisibilityCaptured;
        public bool AppearanceCaptured;
        public bool VisibilityTouched;
        public bool AppearanceTouched;

        public bool ShouldRestoreVisibility => VisibilityTouched && VisibilityCaptured;
        public bool ShouldRestoreAppearance => AppearanceTouched && AppearanceCaptured;

        public void Plan(bool affectsVisibility, bool affectsAppearance)
        {
            if (affectsVisibility) PlannedCaptureVisibility = true;
            if (affectsAppearance) PlannedCaptureAppearance = true;
        }

        public bool PrepareForActivation(
            bool affectsVisibility,
            bool affectsAppearance,
            Func<bool, bool, ExportCaptureOutcome> capture)
        {
            if (!affectsVisibility && !affectsAppearance)
                return true;

            var captureVisibility = (affectsVisibility || PlannedCaptureVisibility) && !VisibilityCaptureAttempted;
            var captureAppearance = (affectsAppearance || PlannedCaptureAppearance) && !AppearanceCaptureAttempted;
            if (captureVisibility || captureAppearance)
            {
                if (captureVisibility) VisibilityCaptureAttempted = true;
                if (captureAppearance) AppearanceCaptureAttempted = true;
                if (capture != null)
                {
                    var outcome = capture(captureVisibility, captureAppearance);
                    if (captureVisibility && outcome.VisibilityCaptured) VisibilityCaptured = true;
                    if (captureAppearance && outcome.AppearanceCaptured) AppearanceCaptured = true;
                }
            }

            if ((affectsVisibility && !VisibilityCaptured) || (affectsAppearance && !AppearanceCaptured))
                return false;

            if (affectsVisibility) VisibilityTouched = true;
            if (affectsAppearance) AppearanceTouched = true;
            return true;
        }
    }

    internal static class SavedViewpointMaterialOverrideClassifier
    {
        public static MaterialOverrideClassification Classify(
            double originalTransparency,
            double permanentTransparency,
            double activeTransparency,
            ExportRgbColor? originalColor,
            ExportRgbColor? permanentColor,
            ExportRgbColor? activeColor,
            bool originalEqualsPermanentRef,
            bool originalEqualsActiveRef,
            bool permanentEqualsActiveRef)
        {
            var result = new MaterialOverrideClassification
            {
                KeepPermanentTransparency = Math.Abs(permanentTransparency - originalTransparency) > 1e-6,
                KeepTemporaryTransparency = Math.Abs(activeTransparency - permanentTransparency) > 1e-6,
                KeepPermanentColor = permanentColor.HasValue && ColorsDiffer(permanentColor, originalColor),
                KeepTemporaryColor = activeColor.HasValue && ColorsDiffer(activeColor, permanentColor),
            };
            result.DisposeOriginalColor = originalColor.HasValue &&
                (!result.KeepPermanentColor || !originalEqualsPermanentRef) &&
                (!result.KeepTemporaryColor || !originalEqualsActiveRef);
            result.DisposePermanentColor = permanentColor.HasValue &&
                !result.KeepPermanentColor &&
                !originalEqualsPermanentRef &&
                (!result.KeepTemporaryColor || !permanentEqualsActiveRef);
            result.DisposeActiveColor = activeColor.HasValue &&
                !result.KeepTemporaryColor &&
                !originalEqualsActiveRef &&
                !permanentEqualsActiveRef;
            return result;
        }

        public static bool ColorsDiffer(ExportRgbColor? left, ExportRgbColor? right)
        {
            if (!left.HasValue && !right.HasValue) return false;
            if (!left.HasValue || !right.HasValue) return true;
            return Math.Abs(left.Value.R - right.Value.R) > 1e-6 ||
                   Math.Abs(left.Value.G - right.Value.G) > 1e-6 ||
                   Math.Abs(left.Value.B - right.Value.B) > 1e-6;
        }

        public static long NormalizeDoubleBits(double value) =>
            BitConverter.DoubleToInt64Bits(value == 0.0 ? 0.0 : value);

        public static Tuple<long, long, long> ColorKey(double r, double g, double b) =>
            Tuple.Create(NormalizeDoubleBits(r), NormalizeDoubleBits(g), NormalizeDoubleBits(b));
    }
}
