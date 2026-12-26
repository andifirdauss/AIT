namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting
{
    // Wilson 90% intervals: a near-perfect handful of observations does not imply a certain winner.
    private static (decimal Rate, double Low, double High) Score(int passed, int total)
    {
        const double z = 1.6448536269514722;
        var rate = (double)passed / total;
        var center = passed + z * z / 2;
        var margin = z * Math.Sqrt(passed * (1 - rate) + z * z / 4);
        var divisor = total + z * z;
        return ((decimal)passed / total, (center - margin) / divisor, (center + margin) / divisor);
    }
}
