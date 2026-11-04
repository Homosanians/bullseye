namespace Bullseye.Control.Domain.Modules;

/// <summary>
/// The licence flag of a project decision (D3): ready, not used. Checked by <c>ModuleGate</c> and shown as <c>licensed</c> in
/// <c>GET /api/v1/modules</c>; paid add-ons, SaaS tiers or trials later change only this answer.
/// </summary>
public static class ModuleLicence
{
    /// <summary>True: every module is licensed today.</summary>
    public static bool IsGranted(string moduleId)
    {
        ArgumentException.ThrowIfNullOrEmpty(moduleId);
        return true;
    }
}
