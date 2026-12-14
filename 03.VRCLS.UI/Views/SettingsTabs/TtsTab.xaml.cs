using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using VRCLS.UI.Services;
using VRCLS.UI.ViewModels;
using VRCLS.UI.Views;

namespace VRCLS.UI.Views.SettingsTabs
{
    public partial class TtsTab : UserControl
    {
        public TtsTab()
        {
            InitializeComponent();
        }

        private void OnFlashKeyLoaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is SettingsViewModel vm) FlashKeyBox.Password = vm.FlashApiKey;
        }

        private void OnFlashKeyLostFocus(object sender, RoutedEventArgs e)
        {
            if (DataContext is SettingsViewModel vm) vm.FlashApiKey = FlashKeyBox.Password.Trim();
        }

        private void OnImportFlashVoices(object sender, RoutedEventArgs e)
        {
            if (DataContext is not SettingsViewModel vm) return;
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Flash 音色列表|*.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var map = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>(
                    System.IO.File.ReadAllText(dialog.FileName, System.Text.Encoding.UTF8));
                var url = vm.FlashBaseUrl.Trim().TrimEnd('/');
                const string path = "/services/audio/tts/SpeechSynthesizer";
                if (url.EndsWith(path, StringComparison.Ordinal)) url = url[..^path.Length];
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.AbsolutePath == "/") url += "/api/v1";
                var ids = new List<string>();
                if (map != null && map.TryGetValue(url + "/services/", out var values) && values != null)
                    foreach (var id in values)
                        if (id != null && id.StartsWith(vm.FlashModel.Trim() + "-", StringComparison.Ordinal))
                            ids.Add(id);
                if (ids.Count == 0) throw new System.IO.InvalidDataException();
                ids.Add(VRCLS.Services.Tts.FlashTtsClient.Nagi);
                FlashVoices.ItemsSource = ids;
                vm.FlashVoice = ids[0];
                FlashVoices.Text = ids[0];
                FlashVoices.IsDropDownOpen = true;
            }
            catch (Exception ex) when (ex is System.IO.IOException or System.Text.Json.JsonException
                                       or UnauthorizedAccessException or System.IO.InvalidDataException)
            {
                MessageBox.Show("未读取到匹配的音色，请核对文件、模型和 Base URL。", "导入音色");
            }
        }

        private void OnOpenEdgeTtsVoicePicker(object sender, RoutedEventArgs e)
        {
            if (DataContext is not SettingsViewModel vm)
            {
                return;
            }

            OpenTtsVoicePicker(
                vm,
                vm.TtsVoiceName,
                value => vm.TtsVoiceName = value,
                () => EdgeTtsVoiceCatalogService.GetVoicesAsync(),
                EdgeTtsVoicePickerWindow.GetEdgeVoiceLanguageLabel);
        }

        private void OnOpenQwenTtsVoicePicker(object sender, RoutedEventArgs e)
        {
            if (DataContext is not SettingsViewModel vm)
            {
                return;
            }

            OpenTtsVoicePicker(
                vm,
                vm.QwenTtsVoiceName,
                value => vm.QwenTtsVoiceName = value,
                () => vm.GetQwenTtsVoicesAsync(),
                EdgeTtsVoicePickerWindow.GetQwenVoiceLanguageLabel);
        }

        private void OnOpenMossTtsVoicePicker(object sender, RoutedEventArgs e)
        {
            if (DataContext is not SettingsViewModel vm)
            {
                return;
            }

            OpenTtsVoicePicker(
                vm,
                vm.MossTtsVoiceName,
                value => vm.MossTtsVoiceName = value,
                () => vm.GetMossTtsVoicesAsync(),
                EdgeTtsVoicePickerWindow.GetMossVoiceLanguageLabel);
        }

        private void OnOpenOmniVoiceTtsVoicePicker(object sender, RoutedEventArgs e)
        {
            if (DataContext is not SettingsViewModel vm)
            {
                return;
            }

            OpenTtsVoicePicker(
                vm,
                vm.OmniVoiceTtsVoiceName,
                value => vm.OmniVoiceTtsVoiceName = value,
                () => vm.GetOmniVoiceTtsVoicesAsync(),
                EdgeTtsVoicePickerWindow.GetOmniVoiceVoiceLanguageLabel);
        }

        private void OnOpenTtsVoiceCloneProfiles(object sender, RoutedEventArgs e)
        {
            if (DataContext is not SettingsViewModel vm)
            {
                return;
            }

            var window = new TtsVoiceCloneProfilesWindow(
                vm.GetTtsVoiceClonePresetsSnapshot(),
                vm.SelectedTtsVoiceClonePresetId,
                vm.TtsProvider,
                vm.GetTtsVoiceClonePresetMarketAsync,
                vm.DownloadTtsVoiceClonePresetPackageAsync);

            if (NonTopmostPopupHelper.ShowDialog(window, Window.GetWindow(this)) == true)
            {
                vm.ReplaceTtsVoiceClonePresets(window.Presets, window.SelectedPresetId);
            }
        }

        private void OpenTtsVoicePicker(
            SettingsViewModel vm,
            string currentVoiceName,
            Action<string> applyVoiceName,
            Func<Task<IReadOnlyList<string>>> loadVoicesAsync,
            Func<string, string> getVoiceLanguageLabel)
        {
            var picker = new EdgeTtsVoicePickerWindow(
                currentVoiceName,
                vm.PreviewTtsVoiceAsync,
                loadVoicesAsync,
                getVoiceLanguageLabel);

            if (NonTopmostPopupHelper.ShowDialog(picker, Window.GetWindow(this)) == true)
            {
                applyVoiceName(picker.SelectedVoiceName);
            }
        }

    }
}
