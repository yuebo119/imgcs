namespace ImgCs.Imaging;

/// <summary>选项值域的 init 校验（ADR-027 三层规则第一层）：单字段值域错误在构造时抛。</summary>
internal static class OptionRange
{
    public static void Int(int value, int min, int max, string name)
    {
        if (value < min || value > max)
        {
            throw new ArgumentOutOfRangeException(name, $"{name} 范围 {min} 至 {max}");
        }
    }

    public static void Double(double value, double min, double max, string name)
    {
        if (!(value >= min && value <= max))
        {
            throw new ArgumentOutOfRangeException(name, $"{name} 范围 {min} 至 {max}");
        }
    }

    /// <summary>枚举必须是已定义值。</summary>
    public static void Defined<T>(T value, string name) where T : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(name, $"{name} 不是已定义的枚举值。");
        }
    }
}
