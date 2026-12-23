namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// 与 oracle 脚本中 mulberry32 一致的确定性伪随机数，供 WSMeans 初始化使用；
/// 官方实现使用 Math.random，替换后结果可复现并与黄金向量逐位一致。
/// </summary>
internal sealed class DeterministicRandom
{
    public const uint DefaultSeed = 0x9E3779B9u;

    private uint _state;

    public DeterministicRandom(uint seed = DefaultSeed) => _state = seed;

    public double NextDouble()
    {
        unchecked
        {
            _state += 0x6D2B79F5u;
            var t = _state;
            t = (t ^ (t >> 15)) * (t | 1u);
            t = (t + ((t ^ (t >> 7)) * (t | 61u))) ^ t;
            return (t ^ (t >> 14)) / 4294967296.0;
        }
    }
}
