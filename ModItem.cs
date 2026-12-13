namespace StoneLauncher
{
    public class ModItem
    {
        public string FileName { get; set; } = string.Empty;
        public string FullPath { get; set; } = string.Empty;
        public bool IsEnabled { get; set; }
        public string DisplayName => FileName.Replace(".jar.disabled", "").Replace(".jar", "");
    }
}
