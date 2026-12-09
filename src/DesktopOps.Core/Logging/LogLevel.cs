namespace DesktopOps.Core.Logging;

/// <summary>结构化日志级别。</summary>
public enum LogLevel
{
    /// <summary>诊断细节。</summary>
    Trace,

    /// <summary>调试信息。</summary>
    Debug,

    /// <summary>常规运行信息。</summary>
    Information,

    /// <summary>需要关注但不阻断流程。</summary>
    Warning,

    /// <summary>步骤或运行失败。</summary>
    Error,

    /// <summary>严重错误。</summary>
    Critical
}
