namespace SmartX.Core.Analytics;

// Running mean and variance without storing the history. Welford's method avoids the sum of
// squares, which loses precision on large, steady readings like a 2400 W meter.
public sealed class WelfordAccumulator
{
    // Samples needed before the baseline is trusted.
    public const int WarmUpSamples = 12;

    private double _mean;
    private double _sumOfSquaredDeltas;

    public long Count { get; private set; }

    public double Mean => Count == 0 ? 0d : _mean;

    // Sample variance, using n - 1 because these readings are an ongoing sample.
    public double Variance => Count < 2 ? 0d : _sumOfSquaredDeltas / (Count - 1);

    public double StandardDeviation => Math.Sqrt(Variance);

    // True once there are enough samples to score against. Below this a single reading moves
    // the mean so much that almost anything looks anomalous.
    public bool IsWarm => Count >= WarmUpSamples;

    public void Add(double value)
    {
        // A NaN or infinity would poison the mean for every later reading.
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return;
        }

        Count++;

        double deltaBefore = value - _mean;
        _mean += deltaBefore / Count;
        _sumOfSquaredDeltas += deltaBefore * (value - _mean);
    }

    // How many standard deviations value is from this node's own baseline. Scoring each node
    // against itself lets a soil probe and a power meter be compared on the same scale.
    public double ZScore(double value)
    {
        if (!IsWarm)
        {
            return 0d;
        }

        double deviation = StandardDeviation;

        // A flat signal has no spread to divide by.
        if (deviation < 1e-9)
        {
            return 0d;
        }

        return (value - Mean) / deviation;
    }

    public void Reset()
    {
        Count = 0;
        _mean = 0d;
        _sumOfSquaredDeltas = 0d;
    }
}
