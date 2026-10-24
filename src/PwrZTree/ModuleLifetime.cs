using System.Management.Automation;

namespace PwrZTree;

/// <summary>
/// The module's import and removal: the hotkey is bound on import (in an
/// interactive console) and unbound on removal, and the shared runspace closes.
/// </summary>
public sealed class ModuleLifetime : IModuleAssemblyInitializer, IModuleAssemblyCleanup
{
    /// <inheritdoc/>
    public void OnImport() => SessionHotKey.Install();

    /// <inheritdoc/>
    public void OnRemove(PSModuleInfo psModuleInfo)
    {
        SessionHotKey.Uninstall();
        ProviderSpace.DisposeGlobal();
    }
}