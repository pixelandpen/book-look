using BookLook.Domain.Unions;

namespace BookLook.UnitTests;

public sealed class CheckoutUrgencyTests
{
    private static readonly DateOnly Today = new(2026, 12, 3);

    [Fact]
    public void Evaluate_ReturnsOverdue_WhenDueDateIsInThePast()
    {
        var urgency = CheckoutUrgencyEvaluator.Evaluate(
            firstCheckedOutOn: Today.AddDays(-24),
            dueDate: Today.AddDays(-3),
            returnedOn: null,
            today: Today);

        var overdue = Assert.IsType<Overdue>(urgency);
        Assert.Equal(3, overdue.DaysOverdue);
        Assert.Equal("overdue", urgency.ToStatusCode());
        Assert.Equal("3 days overdue", urgency.ToDisplayLabel());
    }

    [Theory]
    [InlineData(0, "Due today")]
    [InlineData(1, "Due tomorrow")]
    [InlineData(3, "Due in 3 days")]
    public void Evaluate_ReturnsAlmostDue_WithinThresholdDays(int daysRemaining, string expectedLabel)
    {
        var urgency = CheckoutUrgencyEvaluator.Evaluate(
            firstCheckedOutOn: Today.AddDays(-18),
            dueDate: Today.AddDays(daysRemaining),
            returnedOn: null,
            today: Today,
            almostDueThresholdDays: 3);

        var almostDue = Assert.IsType<AlmostDue>(urgency);
        Assert.Equal(daysRemaining, almostDue.DaysRemaining);
        Assert.Equal("almost_due", urgency.ToStatusCode());
        Assert.Equal(expectedLabel, urgency.ToDisplayLabel());
    }

    [Fact]
    public void Evaluate_ReturnsOnTime_WhenBeyondThreshold()
    {
        var urgency = CheckoutUrgencyEvaluator.Evaluate(
            firstCheckedOutOn: Today.AddDays(-5),
            dueDate: Today.AddDays(10),
            returnedOn: null,
            today: Today,
            almostDueThresholdDays: 3);

        var onTime = Assert.IsType<OnTime>(urgency);
        Assert.Equal(10, onTime.DaysRemaining);
        Assert.Equal("on_time", urgency.ToStatusCode());
    }

    [Fact]
    public void Evaluate_ReturnsReturnedWithDateRange_WhenReturnedOnIsSet()
    {
        var checkedOut = new DateOnly(2026, 11, 1);
        var returned = new DateOnly(2026, 11, 19);

        var urgency = CheckoutUrgencyEvaluator.Evaluate(
            firstCheckedOutOn: checkedOut,
            dueDate: new DateOnly(2026, 11, 22),
            returnedOn: returned,
            today: Today);

        var ret = Assert.IsType<Returned>(urgency);
        Assert.Equal(checkedOut, ret.CheckedOutOn);
        Assert.Equal(returned, ret.ReturnedOn);
        Assert.Equal(18, ret.TotalDaysHeld);
        Assert.Equal("returned", urgency.ToStatusCode());
        Assert.Equal("Returned (18 days)", urgency.ToDisplayLabel());
    }
}
