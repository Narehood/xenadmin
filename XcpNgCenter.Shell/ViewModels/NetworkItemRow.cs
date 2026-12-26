namespace XcpNgCenter.Shell.ViewModels;

public sealed class NetworkItemRow
{
    // Pool/host summaries replace these rows on refresh. Commands always resolve
    // Target and revalidate against the current cache, including after confirmation.
    internal readonly record struct ActionState(string? EditError, string? RemoveError, bool IsBond, string? BondError);
    internal Lazy<ActionState>? DisplayActions { get; init; }

    public NetworkItemRow(
        string primary,
        string secondary,
        string detail,
        string size,
        string meta,
        XenAPI.IXenObject? target = null,
        string tags = "")
    {
        Primary = primary;
        Secondary = secondary;
        Detail = detail;
        Size = size;
        Meta = meta;
        Target = target;
        Tags = tags;
    }

    public string Primary { get; }
    public string Secondary { get; }
    public string Detail { get; }
    public string Size { get; }
    public string Meta { get; }
    public XenAPI.IXenObject? Target { get; }
    public string Tags { get; }
    public bool HasTags => Tags.Length > 0;
    public bool HasActions => Target != null;
    public bool IsVmInterface => Target is XenAPI.VIF;
    public bool IsBond => DisplayActions?.Value.IsBond
        ?? (Target is XenAPI.Network network && Services.BondManagement.IsBondNetwork(network));
    public string? BondError => Target is not XenAPI.Network network || !IsBond
        ? "Select a bond network."
        : DisplayActions != null ? DisplayActions.Value.BondError : Services.BondManagement.ExistingError(network);
    public bool CanManageBond => IsBond && BondError == null;
    public string ToggleLabel => Target is XenAPI.VIF { currently_attached: true } ? "Disconnect" : "Connect";
    public string? EditError => DisplayActions != null ? DisplayActions.Value.EditError : Target switch
    {
        XenAPI.Network network => Services.NetworkManagement.EditNetworkError(network),
        XenAPI.VIF vif => Services.NetworkManagement.VifError(vif),
        _ => "Select a network or interface."
    };
    public string? RemoveError => DisplayActions != null ? DisplayActions.Value.RemoveError : Target switch
    {
        XenAPI.Network network when network.IsSriov() => Services.SriovNetworkManagement.RemovalError(network),
        XenAPI.Network network => Services.NetworkManagement.RemoveNetworkError(network),
        _ => EditError
    };
    public bool CanEdit => EditError == null;
    public bool CanRemove => RemoveError == null;
    public bool CanToggle => Target is XenAPI.VIF vif && Services.NetworkManagement.VifError(vif, true) == null;
}
