using System.Numerics;
using Qubit.NET.Math;

namespace Qubit.NET.Gates;

/// <summary>
/// Represents a quantum gate used in a quantum circuit simulation.
/// Encapsulates the gate type, matrix representation, target qubits,
/// and optional control qubits for controlled operations.
/// </summary>
internal sealed record Gate
{
    public GateType GateType { get; set; }

    /// <summary>
    /// The gate's unitary matrix. Null for measurements, resets and noise, which is
    /// not a unitary operation.
    /// </summary>
    public Complex[,]? Matrix { get; set; }

    /// <summary>Qubits the gate acts on. Empty is never valid for a recorded gate.</summary>
    public int[] TargetQubits { get; set; } = [];

    /// <summary>Control qubits, empty for uncontrolled gates.</summary>
    public int[] ControlQubits { get; set; } = [];

    /// <summary>
    /// Classical bits this gate is conditioned on and the value each must hold, empty if it
    /// always runs. Nested <see cref="QuantumCircuit.When"/> bodies contribute one entry each.
    /// </summary>
    public (int Bit, int Value)[] Conditions { get; set; } = [];

    /// <summary>
    /// For measurement gates, the classical bit each measured qubit writes into,
    /// positionally matching <see cref="TargetQubits"/>.
    /// </summary>
    public int[] ClassicalBits { get; set; } = [];

    /// <summary>
    /// The angles a parameterized gate was built from, in declaration order. Kept because
    /// recovering them from the matrix afterwards is lossy around wrapping and sign.
    /// </summary>
    public double[] Parameters { get; set; } = [];

    /// <summary>Whether every condition is satisfied by the given classical bits.</summary>
    public bool ConditionsHold(int[] classicalBits) =>
        Conditions.All(c => classicalBits[c.Bit] == c.Value);

    /// <summary>
    /// The gates that undo this one. Always built from named gates where the original was,
    /// so an inverted circuit can still be drawn and exported.
    /// </summary>
    public Gate[] Inverse() => GateType switch
    {
        // There is no named inverse for these, but SX * SX = X, so SX * X undoes SX exactly.
        GateType.SX => [this, this with { GateType = GateType.X, Matrix = QuantumGates.X }],
        GateType.SY => [this, this with { GateType = GateType.Y, Matrix = QuantumGates.Y }],
        GateType.Measure => throw new InvalidOperationException("A measurement cannot be inverted."),
        GateType.Reset => throw new InvalidOperationException("A qubit reset cannot be inverted."),
        _ when Matrix is null => throw new InvalidOperationException("Noise cannot be inverted."),
        _ =>
        [
            this with
            {
                GateType = GateType switch
                {
                    GateType.S or GateType.SZ => GateType.Sdag,
                    GateType.Sdag => GateType.S,
                    GateType.T => GateType.Tdag,
                    GateType.Tdag => GateType.T,
                    _ => GateType
                },
                Matrix = QuantumMath.Adjoint(Matrix!),
                // U3(theta, phi, lambda) inverts to U3(-theta, -lambda, -phi).
                Parameters = Parameters.Length == 3
                    ? [-Parameters[0], -Parameters[2], -Parameters[1]]
                    : Parameters.Select(angle => -angle).ToArray()
            }
        ]
    };
}
