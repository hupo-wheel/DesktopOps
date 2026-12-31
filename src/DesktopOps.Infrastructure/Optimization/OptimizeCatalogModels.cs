namespace DesktopOps.Infrastructure.Optimization;

/// <summary>优化清单加载或校验失败。</summary>
public sealed class OptimizeCatalogException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="manifestFile">出错的清单文件。</param>
    /// <param name="message">失败说明。</param>
    public OptimizeCatalogException(string manifestFile, string message)
        : base(string.IsNullOrEmpty(manifestFile) ? message : $"{manifestFile}: {message}")
        => ManifestFile = manifestFile;

    /// <summary>出错的清单文件。</summary>
    public string ManifestFile { get; }
}

/// <summary>Dism++ 式系统优化清单（manifests/optimize/*.yaml）。</summary>
public sealed class OptimizeCatalog
{
    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 optimize.catalog。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public OptimizeCatalogMetadata? Metadata { get; set; }

    /// <summary>优化分组。</summary>
    public List<OptimizeGroup> Groups { get; set; } = [];

    /// <summary>枚举全部条目。</summary>
    /// <returns>按清单顺序排列的条目。</returns>
    public IEnumerable<OptimizeItem> AllItems() => Groups.SelectMany(group => group.Items);
}

/// <summary>优化清单元数据。</summary>
public sealed class OptimizeCatalogMetadata
{
    /// <summary>清单标识。</summary>
    public string? Id { get; set; }

    /// <summary>显示名称。</summary>
    public string? DisplayName { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }

    /// <summary>数据来源署名（第三方许可证要求）。</summary>
    public string? Attribution { get; set; }
}

/// <summary>优化分组。</summary>
public sealed class OptimizeGroup
{
    /// <summary>分组标识（如 g01）。</summary>
    public string? Id { get; set; }

    /// <summary>分组名称。</summary>
    public string? Name { get; set; }

    /// <summary>分组内条目。</summary>
    public List<OptimizeItem> Items { get; set; } = [];
}

/// <summary>优化条目：复选框（整体开关）或组合框（多选一）。</summary>
public sealed class OptimizeItem
{
    /// <summary>条目标识（如 g01-i02）。</summary>
    public string? Id { get; set; }

    /// <summary>条目名称。</summary>
    public string? Name { get; set; }

    /// <summary>条目类型：checkbox 或 combo。</summary>
    public string? Kind { get; set; }

    /// <summary>来源数据的警告文案（可选）。</summary>
    public string? Warning { get; set; }

    /// <summary>导入备注（例如个别操作不支持时说明，可选）。</summary>
    public string? Note { get; set; }

    /// <summary>适用条件（可选；为空表示无条件）。</summary>
    public OptimizeCondition? Condition { get; set; }

    /// <summary>执行后是否需要刷新资源管理器。</summary>
    public bool NotifyExplorer { get; set; }

    /// <summary>checkbox 条目的操作列表。</summary>
    public List<OptimizeOperation> Operations { get; set; } = [];

    /// <summary>combo 条目的可选项列表。</summary>
    public List<OptimizeOption> Options { get; set; } = [];
}

/// <summary>combo 条目的一个可选项。</summary>
public sealed class OptimizeOption
{
    /// <summary>选项标识。</summary>
    public string? Id { get; set; }

    /// <summary>选项名称（用户可见）。</summary>
    public string? Name { get; set; }

    /// <summary>选中该选项时执行的操作。</summary>
    public List<OptimizeOperation> Operations { get; set; } = [];

    /// <summary>执行后是否需要刷新资源管理器。</summary>
    public bool NotifyExplorer { get; set; }
}

/// <summary>单条优化操作。</summary>
public sealed class OptimizeOperation
{
    /// <summary>操作类型：regWrite / regDelete / regMove / regBitSet / serviceStart / hibernate / wfpNetworkEvents / command / assetWrite。</summary>
    public string? Kind { get; set; }

    /// <summary>注册表根（HKLM / HKCU / HKU / HKCR）。</summary>
    public string? Hive { get; set; }

    /// <summary>注册表键路径（不含根）。</summary>
    public string? Key { get; set; }

    /// <summary>注册表值名；空字符串表示默认值。</summary>
    public string? Name { get; set; }

    /// <summary>注册表值类型（REG_SZ / REG_EXPAND_SZ / REG_DWORD / REG_QWORD / REG_BINARY）。</summary>
    public string? Type { get; set; }

    /// <summary>注册表值数据（DWORD 为十进制或 0x 前缀十六进制；BINARY 为十六进制串）。</summary>
    public string? Data { get; set; }

    /// <summary>位运算写入：| 表示按位或写回，&amp; 表示按位与写回（Data 恒为十六进制掩码）。</summary>
    public string? Operator { get; set; }

    /// <summary>是否使用 32 位注册表视图（Wow64=True）。</summary>
    public bool X86View { get; set; }

    /// <summary>regMove 的目标根。</summary>
    public string? NewHive { get; set; }

    /// <summary>regMove 的目标键路径。</summary>
    public string? NewKey { get; set; }

    /// <summary>regMove 的目标值名（值移动时必填）。</summary>
    public string? NewName { get; set; }

    /// <summary>serviceStart 的服务名。</summary>
    public string? Service { get; set; }

    /// <summary>serviceStart 的目标启动类型（2 自动 / 3 手动 / 4 禁用）。</summary>
    public int? StartType { get; set; }

    /// <summary>hibernate / wfpNetworkEvents 的开关目标。</summary>
    public bool? Enabled { get; set; }

    /// <summary>command 的完整命令行（首词必须为允许清单中的可执行文件名；含空格的参数用双引号包裹）。</summary>
    public string? Command { get; set; }

    /// <summary>command 可接受的退出码（可选；默认仅 0）。</summary>
    public List<int>? OkExitCodes { get; set; }

    /// <summary>regBitSet 的目标字节下标（REG_BINARY 值内，从 0 开始）。</summary>
    public int? ByteIndex { get; set; }

    /// <summary>regBitSet 的目标位下标（0-7，0 为最低位）。</summary>
    public int? Bit { get; set; }

    /// <summary>assetWrite 的内置资产名（白名单：blank.ico）。</summary>
    public string? Asset { get; set; }

    /// <summary>assetWrite 的目标路径（白名单：%systemroot%\\BlankOverlay.ico）。</summary>
    public string? Path { get; set; }
}

/// <summary>结构化适用条件（布尔树）。</summary>
public sealed class OptimizeCondition
{
    /// <summary>条件类型：and / or / not / os / arch / reg / file / service。</summary>
    public string? Kind { get; set; }

    /// <summary>os 条件比较符：=、&lt;、&lt;=、&gt;、&gt;=、&lt;&gt;；空字符串视为 =。</summary>
    public string? Op { get; set; }

    /// <summary>os 条件版本号（如 10.0、10.0.22000）。</summary>
    public string? Version { get; set; }

    /// <summary>arch 条件目标架构：x64 或 x86。</summary>
    public string? Arch { get; set; }

    /// <summary>reg 条件根。</summary>
    public string? Hive { get; set; }

    /// <summary>reg 条件键路径。</summary>
    public string? Key { get; set; }

    /// <summary>reg 条件值名（为空表示只判断键存在）。</summary>
    public string? Name { get; set; }

    /// <summary>reg 条件值类型（与 Data 成对出现时比较数据）。</summary>
    public string? Type { get; set; }

    /// <summary>reg 条件值数据。</summary>
    public string? Data { get; set; }

    /// <summary>reg 条件比较方式：&amp; 表示 (值 &amp; Data) == Data 的位掩码测试（Data 恒为十六进制）。</summary>
    public string? Compare { get; set; }

    /// <summary>reg 条件是否使用 32 位注册表视图。</summary>
    public bool X86View { get; set; }

    /// <summary>file 条件路径（支持 %变量%）。</summary>
    public string? Path { get; set; }

    /// <summary>service 条件服务名。</summary>
    public string? Service { get; set; }

    /// <summary>service 条件启动类型比较（为空表示只判断服务存在）。</summary>
    public int? StartType { get; set; }

    /// <summary>and / or / not 的子条件。</summary>
    public List<OptimizeCondition> Children { get; set; } = [];
}

/// <summary>用户在向导中的优化选择。</summary>
public sealed class OptimizeCatalogSelection
{
    /// <summary>勾选的 checkbox 条目标识。</summary>
    public List<string> EnabledItems { get; set; } = [];

    /// <summary>combo 条目选择：条目标识 → 选项标识。</summary>
    public Dictionary<string, string> ComboOptions { get; set; } = [];

    /// <summary>是否没有任何选择。</summary>
    public bool IsEmpty => EnabledItems.Count == 0 && ComboOptions.Count == 0;
}
