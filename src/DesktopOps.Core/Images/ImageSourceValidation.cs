namespace DesktopOps.Core.Images;

/// <summary>SHA256 文本校验与规范化。</summary>
public static class ImageHash
{
    /// <summary>把可选的 SHA256 文本规范化为小写；空白视为未提供。</summary>
    /// <param name="value">用户输入。</param>
    /// <param name="normalized">规范化结果；空白时为空字符串。</param>
    /// <returns>格式有效时返回 true。</returns>
    public static bool TryNormalize(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var trimmed = value.Trim();
        if (trimmed.Length != 64)
        {
            return false;
        }

        foreach (var character in trimmed)
        {
            if (!Uri.IsHexDigit(character))
            {
                return false;
            }
        }

        normalized = trimmed.ToLowerInvariant();
        return true;
    }
}

/// <summary>校验镜像源配置；不访问网络或文件系统。</summary>
public static class ImageSourceValidator
{
    /// <summary>返回全部配置错误；空列表表示格式有效。</summary>
    /// <param name="source">镜像源。</param>
    /// <returns>错误说明列表。</returns>
    public static IReadOnlyList<string> Validate(ImageSourceDescriptor source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var errors = new List<string>();
        var location = source.Location?.Trim() ?? string.Empty;

        if (location.Length == 0)
        {
            errors.Add("源地址不能为空。");
        }
        else
        {
            switch (source.Kind)
            {
                case ImageSourceKind.LocalFile:
                    if (location.StartsWith(@"\\", StringComparison.Ordinal))
                    {
                        errors.Add("UNC 路径请选择“SMB / UNC 共享”源类型。");
                    }
                    else if (!Path.IsPathFullyQualified(location))
                    {
                        errors.Add("本地源必须是绝对路径。");
                    }

                    break;

                case ImageSourceKind.SmbShare:
                    if (!location.StartsWith(@"\\", StringComparison.Ordinal))
                    {
                        errors.Add("SMB 源必须使用 \\\\server\\share 格式的 UNC 路径。");
                    }

                    break;

                case ImageSourceKind.Http:
                    if (!Uri.TryCreate(location, UriKind.Absolute, out var uri)
                        || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                        || string.IsNullOrWhiteSpace(uri.Host))
                    {
                        errors.Add("HTTP 源必须是完整的 http:// 或 https:// 地址。");
                    }
                    else if (!string.IsNullOrEmpty(uri.UserInfo))
                    {
                        errors.Add("请勿在 URL 中嵌入凭据；P2 仅支持匿名 HTTP(S) 访问。");
                    }

                    break;

                case ImageSourceKind.Ed2k:
                    if (!P2PLinkParser.TryParseEd2k(location, out _))
                    {
                        errors.Add("ED2K 源必须是 ed2k://|file|文件名|大小|32位哈希|/ 格式的文件链接。");
                    }

                    break;

                case ImageSourceKind.BitTorrent:
                    if (!P2PLinkParser.IsValidTorrentSource(location))
                    {
                        errors.Add("BT 源必须是 magnet:?xt=urn:btih:... 磁力链接、本地 .torrent 文件或 http(s) .torrent 地址。");
                    }

                    break;

                default:
                    errors.Add("未知的镜像源类型。");
                    break;
            }
        }

        if (!ImageHash.TryNormalize(source.ExpectedSha256, out _))
        {
            errors.Add("期望 SHA256 必须是 64 位十六进制字符串。");
        }

        return errors;
    }
}

/// <summary>生成适合写入日志和界面的源显示文本。</summary>
public static class ImageSourceDisplay
{
    /// <summary>生成脱敏显示文本：HTTP(S) 地址去除用户信息和查询参数。</summary>
    /// <param name="source">镜像源。</param>
    /// <returns>脱敏文本。</returns>
    public static string GetSafeDisplay(ImageSourceDescriptor source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var location = source.Location?.Trim() ?? string.Empty;
        if (source.Kind == ImageSourceKind.Ed2k)
        {
            if (P2PLinkParser.TryParseEd2k(location, out var ed2k) && ed2k is not null)
            {
                return $"ed2k:{ed2k.FileName}（{ed2k.SizeBytes} 字节，{ed2k.FileHashHex[..8]}…）";
            }

            return "(无效的 ED2K 源)";
        }

        if (source.Kind == ImageSourceKind.BitTorrent)
        {
            if (P2PLinkParser.TryParseMagnet(location, out var magnet) && magnet is not null)
            {
                var name = string.IsNullOrWhiteSpace(magnet.DisplayName) ? string.Empty : " " + magnet.DisplayName;
                return $"magnet:btih:{magnet.InfoHashHex[..8]}…{name}";
            }

            var torrentSource = P2PLinkParser.GetTorrentFileSource(location) ?? location;
            if (Uri.TryCreate(torrentSource, UriKind.Absolute, out var torrentUri)
                && (torrentUri.Scheme == Uri.UriSchemeHttp || torrentUri.Scheme == Uri.UriSchemeHttps))
            {
                var torrentBuilder = new UriBuilder(torrentUri)
                {
                    UserName = string.Empty,
                    Password = string.Empty,
                    Query = string.Empty,
                    Fragment = string.Empty
                };
                return torrentBuilder.Uri.GetLeftPart(UriPartial.Path);
            }

            return torrentSource;
        }

        if (source.Kind != ImageSourceKind.Http)
        {
            return location;
        }

        if (!Uri.TryCreate(location, UriKind.Absolute, out var uri))
        {
            return "(无效的 HTTP 源)";
        }

        var builder = new UriBuilder(uri)
        {
            UserName = string.Empty,
            Password = string.Empty,
            Query = string.Empty,
            Fragment = string.Empty
        };

        return builder.Uri.GetLeftPart(UriPartial.Path);
    }
}
