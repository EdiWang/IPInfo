using IPInfo.Providers;

namespace IPInfo.Services;

internal interface IIpLocationProvider : ICombinedProvider
{
    bool IsAvailable { get; }

    DbFileInfo GetFileInfo();

    void TryReload();
}
