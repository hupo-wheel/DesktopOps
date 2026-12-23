namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// material-color-utilities (Apache-2.0) 数学工具的最小移植。
/// </summary>
internal static class MaterialMath
{
    public static double Signum(double num) => num < 0 ? -1.0 : num > 0 ? 1.0 : 0.0;

    public static double SanitizeDegreesDouble(double degrees)
    {
        var sanitized = degrees % 360.0;
        return sanitized < 0 ? sanitized + 360.0 : sanitized;
    }

    public static int SanitizeDegreesInt(int degrees)
    {
        var sanitized = degrees % 360;
        return sanitized < 0 ? sanitized + 360 : sanitized;
    }

    /// <summary>JS Math.round：.5 向正无穷取整（与 Math.Round 的银行家舍入不同）。</summary>
    public static double RoundHalfUp(double value) => Math.Floor(value + 0.5);

    public static double ClampDouble(double min, double max, double value)
        => Math.Max(min, Math.Min(max, value));

    public static double Lerp(double start, double stop, double amount)
        => (1.0 - amount) * start + amount * stop;

    public static double DifferenceDegrees(double a, double b)
        => 180.0 - Math.Abs(Math.Abs(a - b) - 180.0);

    /// <summary>
    /// 与官方 matrixMultiply(row, matrix) 一致：结果第 i 项为 row 与 matrix 第 i 行的点积。
    /// </summary>
    public static double[] MatrixMultiply(double[] row, double[][] matrix) =>
    [
        row[0] * matrix[0][0] + row[1] * matrix[0][1] + row[2] * matrix[0][2],
        row[0] * matrix[1][0] + row[1] * matrix[1][1] + row[2] * matrix[1][2],
        row[0] * matrix[2][0] + row[1] * matrix[2][1] + row[2] * matrix[2][2],
    ];

    public static int ClampInt(int min, int max, int value)
        => Math.Max(min, Math.Min(max, value));
}
