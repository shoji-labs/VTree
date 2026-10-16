using System.Management.Automation;

namespace PwrZTree;

/// <summary>Closes the module's shared runspace when the module is removed.</summary>
public sealed class ModuleLifetime : IModuleAssemblyCleanup
{
    /// <inheritdoc/>
    public void OnRemove(PSModuleInfo psModuleInfo) => ProviderSpace.DisposeGlobal();
}
