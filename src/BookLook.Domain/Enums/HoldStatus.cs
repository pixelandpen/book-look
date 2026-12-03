namespace BookLook.Domain.Enums;

/// <summary>
/// Status of a patron's hold request at KPL or WPL.
/// </summary>
public enum HoldStatus
{
    ReadyForPickup = 1,
    InTransit = 2,
    Pending = 3,
    Suspended = 4,
    Cancelled = 5
}
