namespace Qubit.NET.Utilities;

/// <summary>
/// A pseudo-random number generator based on .NET's built-in <see cref="System.Random"/>.
/// Used as the default randomness source in the simulator.
/// </summary>
public class PseudoRandomSource : IRandomSource
{
    private readonly Random _random;

    /// <summary>Creates a source with an arbitrary seed, so every run differs.</summary>
    public PseudoRandomSource() => _random = new Random();

    /// <summary>Creates a source that produces the same sequence every time.</summary>
    /// <param name="seed">The seed that selects the sequence.</param>
    public PseudoRandomSource(int seed) => _random = new Random(seed);
    
    /// <summary>
    /// Returns the next pseudo-random double value in the range [0.0, 1.0).
    /// </summary>
    public double NextDouble() => _random.NextDouble();
}