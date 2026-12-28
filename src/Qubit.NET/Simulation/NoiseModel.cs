using Qubit.NET.Gates;

namespace Qubit.NET.Simulation;

/// <summary>
/// Noise that <see cref="Simulator"/> adds to a circuit while running it, so that the same
/// circuit can be run with and without errors. All strengths are probabilities, 0 by default.
/// </summary>
/// <example>
/// <code>
/// var noise = new NoiseModel { Depolarizing = 0.01, ReadoutError = 0.02 };
/// var result = Simulator.Run(qc, 1000, noise)[0];
/// </code>
/// </example>
/// <remarks>
/// The first four act after every gate, on each qubit the gate touches. Measurements and
/// resets do not count as gates; noise already in the circuit does not either.
/// </remarks>
public sealed class NoiseModel
{
    private double _bitFlip, _phaseFlip, _depolarizing, _amplitudeDamping, _readoutError;

    /// <summary>Strength of <see cref="QuantumCircuit.BitFlip"/> after every gate.</summary>
    public double BitFlip { get => _bitFlip; set => _bitFlip = CheckProbability(value); }

    /// <summary>Strength of <see cref="QuantumCircuit.PhaseFlip"/> after every gate.</summary>
    public double PhaseFlip { get => _phaseFlip; set => _phaseFlip = CheckProbability(value); }

    /// <summary>Strength of <see cref="QuantumCircuit.Depolarize"/> after every gate.</summary>
    public double Depolarizing { get => _depolarizing; set => _depolarizing = CheckProbability(value); }

    /// <summary>Strength of <see cref="QuantumCircuit.AmplitudeDamp"/> after every gate.</summary>
    public double AmplitudeDamping { get => _amplitudeDamping; set => _amplitudeDamping = CheckProbability(value); }

    /// <summary>
    /// Chance that each measured bit is reported wrong. The qubit itself is unaffected, but
    /// <see cref="QuantumCircuit.When"/> sees the wrong bit.
    /// </summary>
    public double ReadoutError { get => _readoutError; set => _readoutError = CheckProbability(value); }

    /// <summary>The gate, followed by its noise under the same conditions.</summary>
    internal IEnumerable<Gate> AddTo(Gate gate)
    {
        yield return gate;

        if (gate.Matrix is null) yield break;

        foreach (int qubit in gate.ControlQubits.Concat(gate.TargetQubits))
        foreach (var (type, strength) in new[]
                 {
                     (GateType.BitFlip, BitFlip), (GateType.PhaseFlip, PhaseFlip),
                     (GateType.Depolarize, Depolarizing), (GateType.AmplitudeDamp, AmplitudeDamping)
                 })
        {
            if (strength > 0)
                yield return new Gate
                {
                    GateType = type,
                    TargetQubits = [qubit],
                    Parameters = [strength],
                    Conditions = gate.Conditions
                };
        }
    }

    internal static double CheckProbability(double value, string name = "value") =>
        value is >= 0 and <= 1
            ? value
            : throw new ArgumentOutOfRangeException(name, value, "A probability must be between 0 and 1.");
}
