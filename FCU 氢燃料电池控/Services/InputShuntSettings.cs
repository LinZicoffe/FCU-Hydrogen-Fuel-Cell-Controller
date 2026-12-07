using System;
using System.IO;
using System.Text.Json;
using FCU_氢燃料电池控.Protocol;

namespace FCU_氢燃料电池控.Services
{
    /// <summary>
    /// 把输入采样电阻规格保存到当前用户的 LocalAppData。安装目录通常不可写，所以不放在程序旁边。
    /// </summary>
    public static class InputShuntSettings
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        public static string StoragePath { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FCU氢燃料电池控",
            "input-shunt-mode.json");

        /// <summary>
        /// 启动时读入。没有文件就保持默认 2mΩ。文件损坏或规格无法识别时退回 2mΩ，并带回说明。
        /// </summary>
        public static bool LoadIntoProtocol(out string? error)
        {
            error = null;
            ProtocolConstants.TrySetInputShunt(ProtocolConstants.InputShuntMode.Shunt2mOhm);
            if (!File.Exists(StoragePath))
            {
                return true;
            }

            try
            {
                var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(StoragePath), JsonOptions);
                if (stored != null && Enum.TryParse(stored.InputShuntMode, out ProtocolConstants.InputShuntMode mode) &&
                    ProtocolConstants.TrySetInputShunt(mode))
                {
                    return true;
                }

                error = "输入采样电阻配置无法识别，已改用 2mΩ";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                error = "输入采样电阻配置无法读取，已改用 2mΩ";
            }

            return false;
        }

        /// <summary>
        /// 把当前规格写入配置。写入失败时内存中的值仍然有效。
        /// </summary>
        public static void SaveCurrent()
        {
            string? directory = Path.GetDirectoryName(StoragePath);
            if (string.IsNullOrEmpty(directory))
            {
                throw new InvalidOperationException("输入采样电阻配置路径无效");
            }

            Directory.CreateDirectory(directory);
            string json = JsonSerializer.Serialize(new Stored
            {
                InputShuntMode = ProtocolConstants.InputShunt.ToString()
            }, JsonOptions);
            string temporary = StoragePath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, StoragePath, overwrite: true);
        }

        private sealed class Stored
        {
            public string? InputShuntMode { get; set; }
        }
    }
}
