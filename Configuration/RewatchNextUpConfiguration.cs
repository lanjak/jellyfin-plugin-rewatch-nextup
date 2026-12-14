using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.RewatchNextUp.Configuration;

public class RewatchNextUpConfiguration : BasePluginConfiguration
{
    public bool ContinueFromLatestRewatchPosition { get; set; }
}
