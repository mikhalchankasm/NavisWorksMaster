using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public static class ClashToleranceUnitConverter
    {
        // NW Exchange uses "mi" for miles (nw-exchange-8.0.xsd), unlike the takeoff schemas.
        private static readonly Dictionary<string, string> ExchangeUnitTokens = new Dictionary<string, string>
        {
            { "Meters", "m" }, { "Centimeters", "cm" }, { "Millimeters", "mm" },
            { "Feet", "ft" }, { "Inches", "in" }, { "Yards", "yrd" },
            { "Kilometers", "km" }, { "Miles", "mi" }, { "Micrometers", "um" },
            { "Mils", "mils" }, { "Microinches", "uin" },
        };

        public static string GetExchangeUnitToken(string unitName)
        {
            return ExchangeUnitTokens.TryGetValue(unitName ?? string.Empty, out var token) ? token : null;
        }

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
            var token = (unitToken ?? string.Empty).Trim().ToLowerInvariant();
            if (token == "yd") token = "yrd";
            if (token == "mile") token = "mi";
            foreach (var unit in ExchangeUnitTokens)
            {
                if (unit.Value != token) continue;
                factor = GetMillimetersPerUnit(unit.Key);
                return true;
            }
            factor = 0;
            return false;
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
