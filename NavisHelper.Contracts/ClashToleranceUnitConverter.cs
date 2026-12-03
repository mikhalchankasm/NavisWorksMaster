using System;

namespace NavisHelper.Agent.Contracts
{
    public static class ClashToleranceUnitConverter
    {
        public static double ToMillimeters(double value, string unitName)
        {
            var factor = GetMillimetersPerUnit(unitName);
            return factor == 1.0 ? value : value * factor;
        }

        public static double FromMillimeters(double millimeters, string unitName)
        {
            var factor = GetMillimetersPerUnit(unitName);
            return factor == 1.0 ? millimeters : millimeters / factor;
        }

        public static bool TryGetUnitScaleToMillimeters(string unitToken, out double factor)
        {
            string canonical;
            switch ((unitToken ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "m": canonical = "Meters"; break;
                case "cm": canonical = "Centimeters"; break;
                case "mm": canonical = "Millimeters"; break;
                case "ft": canonical = "Feet"; break;
                case "in": canonical = "Inches"; break;
                case "yrd": canonical = "Yards"; break;
                case "km": canonical = "Kilometers"; break;
                case "mi": canonical = "Miles"; break;
                case "um": canonical = "Micrometers"; break;
                case "mils": canonical = "Mils"; break;
                case "uin": canonical = "Microinches"; break;
                default:
                    factor = 0;
                    return false;
            }

            factor = GetMillimetersPerUnit(canonical);
            return true;
        }

        private static double GetMillimetersPerUnit(string unitName)
        {
            switch ((unitName ?? string.Empty).Trim())
            {
                case "Centimeters": return 10.0;
                case "Meters": return 1000.0;
                case "Kilometers": return 1000000.0;
                case "Inches": return 25.4;
                case "Feet": return 304.8;
                case "Yards": return 914.4;
                case "Miles": return 1609344.0;
                case "Millimeters": return 1.0;
                case "Micrometers": return 0.001;
                case "Mils": return 0.0254;
                case "Microinches": return 0.0000254;
                default:
                    throw new ArgumentOutOfRangeException(nameof(unitName), unitName, "Unsupported Navisworks document units.");
            }
        }
    }
}
