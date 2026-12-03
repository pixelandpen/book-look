namespace BookLook.Domain.Unions;

/// <summary>
/// C# 15 closed hierarchy describing the due-date urgency state of a checkout record.
/// Exhaustive pattern matching is enforced by the compiler without default catch-alls.
/// </summary>
public closed record class CheckoutUrgency;

public sealed record class Overdue(int DaysOverdue) : CheckoutUrgency;

public sealed record class AlmostDue(int DaysRemaining) : CheckoutUrgency;

public sealed record class OnTime(int DaysRemaining) : CheckoutUrgency;

public sealed record class Returned(DateOnly CheckedOutOn, DateOnly ReturnedOn, int TotalDaysHeld) : CheckoutUrgency;

public static class CheckoutUrgencyEvaluator
{
    public const int DefaultAlmostDueThresholdDays = 3;

    public static CheckoutUrgency Evaluate(
        DateOnly firstCheckedOutOn,
        DateOnly dueDate,
        DateOnly? returnedOn,
        DateOnly today,
        int almostDueThresholdDays = DefaultAlmostDueThresholdDays)
    {
        if (returnedOn is { } returned)
        {
            var heldDays = Math.Max(0, returned.DayNumber - firstCheckedOutOn.DayNumber);
            return new Returned(firstCheckedOutOn, returned, heldDays);
        }

        var deltaDays = dueDate.DayNumber - today.DayNumber;

        if (deltaDays < 0)
        {
            return new Overdue(Math.Abs(deltaDays));
        }

        if (deltaDays <= Math.Max(0, almostDueThresholdDays))
        {
            return new AlmostDue(deltaDays);
        }

        return new OnTime(deltaDays);
    }

    public static string ToStatusCode(this CheckoutUrgency urgency) => urgency switch
    {
        Overdue => "overdue",
        AlmostDue => "almost_due",
        OnTime => "on_time",
        Returned => "returned"
    };

    public static string ToDisplayLabel(this CheckoutUrgency urgency) => urgency switch
    {
        Overdue o => o.DaysOverdue == 1 ? "1 day overdue" : $"{o.DaysOverdue} days overdue",
        AlmostDue { DaysRemaining: 0 } => "Due today",
        AlmostDue { DaysRemaining: 1 } => "Due tomorrow",
        AlmostDue a => $"Due in {a.DaysRemaining} days",
        OnTime o => $"Due in {o.DaysRemaining} days",
        Returned r => $"Returned ({r.TotalDaysHeld} {(r.TotalDaysHeld == 1 ? "day" : "days")})"
    };
}
