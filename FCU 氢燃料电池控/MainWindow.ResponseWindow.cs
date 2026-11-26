using System;
using System.IO;
using System.Windows;
using FCU_氢燃料电池控.Protocol;
using FCU_氢燃料电池控.Services;
using HC = HandyControl.Controls;

namespace FCU_氢燃料电池控
{
    public partial class MainWindow
    {
        /// <summary>
        /// 启动时读入上次保存的应答窗口，并显示到串口设置。读失败时退回 200ms。
        /// </summary>
        private void LoadSharedResponseWindow()
        {
            if (!ResponseWindowSettings.LoadIntoProtocol(out string? error))
            {
                UpdateStatus(error ?? "应答窗口配置无效，已改用 200ms");
            }

            txt_ResponseWindowMs.Text = ProtocolConstants.SharedResponseWindowMs.ToString();
        }

        private void Btn_ApplyResponseWindow_Click(object sender, RoutedEventArgs e)
        {
            string entered = txt_ResponseWindowMs.Text.Trim();
            if (!int.TryParse(entered, out int milliseconds) ||
                !ProtocolConstants.TrySetSharedResponseWindowMs(milliseconds))
            {
                txt_ResponseWindowMs.Text = ProtocolConstants.SharedResponseWindowMs.ToString();
                string message = $"应答窗口须为 {ProtocolConstants.SharedResponseWindowMinMs}～{ProtocolConstants.SharedResponseWindowMaxMs} 的整数毫秒";
                UpdateStatus(message);
                HC.Growl.Warning(message);
                return;
            }

            try
            {
                ResponseWindowSettings.SaveCurrent();
                UpdateStatus($"应答窗口已设为 {milliseconds}ms，并已保存到本机");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                UpdateStatus($"应答窗口已设为 {milliseconds}ms，但未能写入本机配置");
                HC.Growl.Warning("应答窗口本次有效，但保存失败，下次启动会恢复上次成功保存的值");
            }
        }
    }
}
