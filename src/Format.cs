using System.Globalization;

namespace SlowMoImpacts
{
    /// <summary>
    /// Number formatting shared by the log lines, the settings file and the player messages. Everything uses the invariant
    /// culture (decimal point, no thousands separator), so a log or settings file reads the same on every computer.
    /// </summary>
    internal static class Fmt
    {
        /// <summary>No decimals: 14.2 gives "14".</summary>
        internal static string F0(float v)
        {
            return v.ToString("0", CultureInfo.InvariantCulture);
        }

        /// <summary>One decimal: 14.23 gives "14.2".</summary>
        internal static string F1(float v)
        {
            return v.ToString("0.0", CultureInfo.InvariantCulture);
        }

        /// <summary>Two decimals.</summary>
        internal static string F2(float v)
        {
            return v.ToString("0.00", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Three decimals. Takes a double, so it also serves the timing lines, which calculate in milliseconds.
        /// </summary>
        internal static string F3(double v)
        {
            return v.ToString("0.000", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Up to three decimals without trailing zeros: 0.5 gives "0.5", 2 gives "2". Used for game speeds and for every number
        /// in the settings file.
        /// </summary>
        internal static string Short(float v)
        {
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>Like <see cref="Short"/>, but large numbers use an exponent: 1E+32 instead of a 33-digit number.</summary>
        internal static string ShortOrExponent(float v)
        {
            return v >= 1000000f ? v.ToString("0.###E+0", CultureInfo.InvariantCulture) : Short(v);
        }
    }
}
