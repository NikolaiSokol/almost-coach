namespace AlmostCoach;

public static class FeedbackText
{
    public static string Format(FeedbackEvent item) => item.Kind switch
    {
        MatchKind.Early => $"{Math.Abs(item.DeltaMetres!.Value):F0} m early",
        MatchKind.Late => $"{item.DeltaMetres!.Value:F0} m late",
        MatchKind.OnTarget => "On target",
        MatchKind.ReferenceDidNotBrake => "Reference didn't brake",
        MatchKind.DriverDidNotBrake => "You didn't brake",
        _ => "Ambiguous comparison (diagnostic)"
    };
}
