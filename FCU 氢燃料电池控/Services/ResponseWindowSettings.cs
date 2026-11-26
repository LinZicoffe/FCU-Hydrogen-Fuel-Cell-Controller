using System;
using System.IO;
using System.Text.Json;
using FCU_氢燃料电池控.Protocol;

namespace FCU_氢燃料电池控.Services
{
    /// <summary>
    /// 把共享应答窗口保存到当前用户的 LocalAppData。安装目录通常不可写，所以不放在程序旁边。
    /// </summary>
    public static class ResponseWindowSettings
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        public static string StoragePath { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FCU氢燃料电池控",
            "shared-response-window.json");

        /// <summary>
        /// 启动时读入。没有文件就保持默认 200ms。文件损坏或超出范围时退回 200ms，并带回说明。
        /// </summary>
        public static bool LoadIntoProtocol(out string? error)
        {
            error = null;
            if (!File.Exists(StoragePath))
            {
                ProtocolConstants.TrySetSharedResponseWindowMs(ProtocolConstants.SharedResponseWindowDefaultMs);
                return true;
            }

            try
            {
                var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(StoragePath), JsonOptions);
                if (stored != null && ProtocolConstants.TrySetSharedResponseWindowMs(stored.SharedResponseWindowMs))
                {
                    return true;
                }

                error = "应答窗口配置超出 50～5000ms，已改用 200ms";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                error = "应答窗口配置无法读取，已改用 200ms";
            }

            ProtocolConstants.TrySetSharedResponseWindowMs(ProtocolConstants.SharedResponseWindowDefaultMs);
            return false;
        }

        /// <summary>
        /// 把当前窗口写入配置。写入失败时内存中的值仍然有效。
        /// </summary>
        public static void SaveCurrent()
        {
            string? directory = Path.GetDirectoryName(StoragePath);
            if (string.IsNullOrEmpty(directory))
            {
                throw new InvalidOperationException("应答窗口配置路径无效");
            }

            Directory.CreateDirectory(directory);
            string json = JsonSerializer.Serialize(new Stored
            {
                SharedResponseWindowMs = ProtocolConstants.SharedResponseWindowMs
            }, JsonOptions);
            string temporary = StoragePath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, StoragePath, overwrite: true);
        }

        private sealed class Stored
        {
            public int SharedResponseWindowMs { get; set; }
        }
    }
}
