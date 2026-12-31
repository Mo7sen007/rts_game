namespace BreadAndPowder.Sim;

public enum UpgradeRejection
{
    None,
    NotFound,
    WrongOwner,
    NotComplete,
    NoUpgrade,
    AlreadyUpgrading,
    NotEnoughTimber,
}

public sealed class UpgradePreview
{
    public Building Building { get; }
    public BuildingDef Target { get; }
    public int TimberCost { get; }
    public int Ticks { get; }
    public bool Legal { get; }
    public UpgradeRejection Rejection { get; }

    internal UpgradePreview(
        Building building,
        BuildingDef target,
        bool legal,
        UpgradeRejection rejection)
    {
        Building = building;
        Target = target;
        TimberCost = target.TimberCost;
        Ticks = target.BuildTicks;
        Legal = legal;
        Rejection = rejection;
    }
}
