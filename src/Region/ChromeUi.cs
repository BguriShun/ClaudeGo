namespace RegionSwitcher;

/// <summary>Asks before closing Chrome, then closes it normally. Chrome is never closed without a yes.</summary>
internal static class ChromeUi
{
    internal sealed record Ready(bool Ok, string Message);

    internal static async Task<Ready> PrepareAsync(IWin32Window owner)
    {
        var status = await Task.Run(() => ChromeLanguages.Read());
        if (!status.Installed || !File.Exists(Path.Combine(status.UserDataDirectory, "Local State")))
            return new(false, "没有找到 Google Chrome 的设置，已跳过 Chrome。");
        if (!await Task.Run(ChromeLanguages.IsRunning)) return new(true, "");
        var answer = MessageBox.Show(owner,
            "Google Chrome 正在运行。修改 Chrome 语言需要先关闭它。" + Environment.NewLine + Environment.NewLine +
            "现在关闭 Chrome 吗？会像点右上角 × 一样正常关闭所有 Chrome 窗口，网页里没保存的内容可能会丢失。" + Environment.NewLine + Environment.NewLine +
            "选“否”则不修改 Chrome。",
            "关闭 Chrome？", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return new(false, "Chrome 仍在运行，这次没有修改 Chrome 语言。");
        bool closed = await ChromeLanguages.CloseAsync(TimeSpan.FromSeconds(15));
        return closed ? new(true, "") :
            new(false, "Chrome 没有完全关闭（可能还在后台运行），这次没有修改 Chrome 语言。请从屏幕右下角托盘退出 Chrome 后再试。");
    }
}
