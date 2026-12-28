using System.Numerics;
using System.Text;
using Qubit.NET.Gates;
using Qubit.NET.Math;
using Qubit.NET.Utilities;

namespace Qubit.NET.Simulation;

/// <summary>
/// Provides functionality to simulate quantum circuits.
/// </summary>
public static class Simulator
{
    /// <summary>
    /// Simulates the quantum circuit by applying gates up to the first measurement,
    /// and then continues the simulation for a specified number of shots,
    /// recording the results of measurements for each run.
    /// </summary>
    /// <param name="qc">The quantum circuit to simulate.</param>
    /// <param name="shots">The number of times the simulation should be run. Default is 1.</param>
    /// <returns>
    /// One <see cref="MeasurementResult"/> per measurement in the circuit, in the order the
    /// measurements appear, each holding the outcome counts across all shots.
    /// Empty if the circuit contains no measurement. A measurement inside a
    /// <see cref="QuantumCircuit.When"/> body only counts the shots in which it ran.
    /// </returns>
    public static IList<MeasurementResult> Run(QuantumCircuit qc, int shots = 1)
    {
        if (qc.Gates.All(g => g.GateType != GateType.Measure)) return new List<MeasurementResult>();

        Complex[] stateVector = new Complex[1 << qc.QubitCount];
        stateVector[0] = new Complex(1, 0);

        foreach (var init in qc.Initializations)
        {
            stateVector = QuantumMath.InitializeState(stateVector, init.QubitIndex, init.Alpha, init.Beta);
        }

        // One result per measurement, created up front so that a conditional measurement
        // skipped in some shot cannot shift the counts of the ones after it.
        List<MeasurementResult> results = qc.Gates
            .Where(g => g.GateType == GateType.Measure)
            .Select(g => new MeasurementResult(new int[1 << g.TargetQubits.Length], g.TargetQubits.Length))
            .ToList();

        // Classical bits are re-derived every shot, so feedforward follows that shot's own
        // measurement outcomes.
        int[] classicalBits = new int[qc.QubitCount];

        // Apply the deterministic prefix (everything before the first measurement) once,
        // then replay only the rest per shot. Every classical bit still reads 0 here.
        int prefix = 0;

        for (; qc.Gates[prefix].GateType != GateType.Measure; prefix++)
            Execute(qc.Gates[prefix], ref stateVector, classicalBits, qc.RandomSource);

        List<Gate> remainingGates = qc.Gates.Skip(prefix).ToList();

        // A single final measurement leaves nothing to replay: every shot samples the same
        // distribution, so there is no need to copy or collapse the state at all.
        if (remainingGates.Count == 1 && remainingGates[0].ConditionsHold(classicalBits))
        {
            double[] cumulative = QuantumMath.CumulativeProbabilities(stateVector, remainingGates[0].TargetQubits);

            for (int i = 0; i < shots; i++)
                results[0].Record(QuantumMath.SampleOutcome(cumulative, qc.RandomSource));

            return results;
        }

        for (int i = 0; i < shots; i++)
        {
            Complex[] shotState = (Complex[])stateVector.Clone();

            Array.Clear(classicalBits, 0, classicalBits.Length);

            int measurementNumber = 0;

            foreach (var gate in remainingGates)
            {
                int? outcome = Execute(gate, ref shotState, classicalBits, qc.RandomSource);

                if (gate.GateType != GateType.Measure) continue;

                if (outcome is { } value) results[measurementNumber].Record(value);

                measurementNumber++;
            }
        }

        return results;
    }

    /// <summary>
    /// Runs one recorded gate or measurement, unless its conditions rule it out. Both
    /// <see cref="QuantumCircuit"/> and <see cref="Run"/> go through here, which is what
    /// keeps a live circuit and its simulation in agreement.
    /// </summary>
    /// <param name="gate">The gate to run.</param>
    /// <param name="state">The state vector, which may be modified in place or replaced.</param>
    /// <param name="classicalBits">Classical bits that conditions read and measurements write.</param>
    /// <param name="random">Source of randomness for measurements.</param>
    /// <returns>
    /// The outcome of a measurement, first measured qubit most significant. Null for a
    /// unitary gate or a measurement that was skipped.
    /// </returns>
    internal static int? Execute(Gate gate, ref Complex[] state, int[] classicalBits, IRandomSource random)
    {
        if (!gate.ConditionsHold(classicalBits)) return null;

        if (gate.GateType != GateType.Measure)
        {
            state = QuantumMath.ApplyGate(state, gate);
            return null;
        }

        int[] qubits = gate.TargetQubits;
        int outcome = QuantumMath.SampleOutcome(QuantumMath.CumulativeProbabilities(state, qubits), random);

        state = QuantumMath.Collapse(state, qubits, outcome);

        for (int b = 0; b < qubits.Length; b++)
            classicalBits[gate.ClassicalBits[b]] = (outcome >> (qubits.Length - 1 - b)) & 1;

        return outcome;
    }

    /// <summary>
    /// Converts the result of a quantum circuit simulation into a human-readable string.
    /// </summary>
    /// <param name="result">The measurement result to format.</param>
    /// <returns>
    /// A string formatted as a dictionary, where keys are binary representations of measurement outcomes,
    /// and values are the counts of how often each outcome occurred.
    /// </returns>
    public static string GetStringResult(this MeasurementResult result) => result.ToString();
}
