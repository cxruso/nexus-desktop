namespace NexusDesktop.Colony.Training;

/// <summary>
/// What counts as a good colony. Most of it is living well; the rest is being good to look at. Neither how big the nest is
/// nor how much is in store counts: that would breed diggers and misers.
/// </summary>
public static class Score
{
    const double Living = 0.7;

    /// <summary>0 to 1. A colony that failed gets at most a tenth, more the longer it lasted: something to improve on.</summary>
    public static double Of(TrialResult r) => r.Survived < 1 ? 0.1 * r.Survived : Living * LivesWell(r) + (1 - Living) * GoodToWatch(r);

    public static double LivesWell(TrialResult r) =>
        0.35 * (1 - Math.Exp(-r.Ants / 150))                              // more is better, but ever less so
        + 0.25 * Math.Clamp((r.Brood - 0.6) / 0.4, 0, 1)
        + 0.2 * r.HeldDry + 0.2 * r.HeldFamine;

    public static double GoodToWatch(TrialResult r) => 0.5 * Lively(r.Busy) + 0.3 * r.Variety + 0.2 * Math.Clamp(r.Individual / 0.5, 0, 1);

    /// <summary>Between 15 and 35 % of the ants busy is right, and more is no better. Then less and less so, to 0 when all sleep or 70 % run about.</summary>
    public static double Lively(double busy) => busy < 0.15 ? busy / 0.15 : busy <= 0.35 ? 1 : Math.Max(0, 1 - (busy - 0.35) / 0.35);
}
