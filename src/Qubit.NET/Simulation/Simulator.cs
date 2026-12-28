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
    /// Simulates the quantum circuit for a number of shots and records the results of its
    /// measurements. Shots share work for as long as their measurement outcomes agree.
    /// </summary>
    /// <param name="qc">The quantum circuit to simulate.</param>
    /// <param name="shots">The number of times the simulation should be run. Default is 1.</param>
    /// <returns>
    /// One <see cref="MeasurementResult"/> per measurement in the circuit, in the order the
    /// measurements appear, each holding the outcome counts across all shots.
    /// Empty if the circuit contains no measurement. A measurement inside a
    /// <see cref="QuantumCircuit.When"/> body only counts the shots in which it ran.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="shots"/> is negative.</exception>
    public static IList<MeasurementResult> Run(QuantumCircuit qc, int shots = 1)
    {
        if (shots < 0) throw new ArgumentOutOfRangeException(nameof(shots), shots, "Shots cannot be negative.");

        if (qc.Gates.All(g => g.GateType != GateType.Measure)) return new List<MeasurementResult>();

        Complex[] stateVector = new Complex[1 << qc.QubitCount];
        stateVector[0] = new Complex(1, 0);

        foreach (var init in qc.Initializations)
        {
            stateVector = QuantumMath.InitializeState(stateVector, init.QubitIndex, init.Alpha, init.Beta);
        }

        // Nothing after the last measurement can change a result.
        Gate[] gates = qc.Gates.Reverse().SkipWhile(g => g.GateType != GateType.Measure).Reverse().ToArray();

        // One result per measurement, created up front so that a conditional measurement
        // skipped in some shot cannot shift the counts of the ones after it.
        MeasurementResult?[] results = gates
            .Select(g => g.GateType == GateType.Measure
                ? new MeasurementResult(new int[1 << g.TargetQubits.Length], g.TargetQubits.Length)
                : null)
            .ToArray();

        if (shots > 0) RunShots(gates, results, 0, stateVector, new int[qc.QubitCount], shots, qc.RandomSource);

        return results.OfType<MeasurementResult>().ToList();
    }

    /// <summary>
    /// Runs the gates from <paramref name="next"/> on for a group of shots that have had the
    /// same outcomes so far, and so share one state. The group splits when outcomes differ.
    /// </summary>
    /// <param name="gates">All gates, the last of which is a measurement.</param>
    /// <param name="results">The result of each gate, null for those that are not measurements.</param>
    /// <param name="next">Index of the first gate still to run.</param>
    /// <param name="state">The group's state, which is overwritten.</param>
    /// <param name="classicalBits">The group's classical bits, which are overwritten.</param>
    /// <param name="shots">Number of shots in the group, at least one.</param>
    /// <param name="random">Source of randomness for measurements.</param>
    private static void RunShots(Gate[] gates, MeasurementResult?[] results, int next, Complex[] state,
        int[] classicalBits, int shots, IRandomSource random)
    {
        int onlyMeasurementsFrom = Array.FindLastIndex(gates, g => g.GateType != GateType.Measure) + 1;

        for (; next < gates.Length; next++)
        {
            // A single shot is not sampled jointly: it uses one roll per measurement, so the
            // same seed gives the same outcomes as the live circuit.
            if (shots > 1 && next >= onlyMeasurementsFrom)
            {
                SampleMeasurements(gates, results, next, state, classicalBits, shots, random);
                return;
            }

            Gate gate = gates[next];

            if (!gate.ConditionsHold(classicalBits)) continue;

            if (gate.GateType is not (GateType.Measure or GateType.Reset))
            {
                state = QuantumMath.ApplyGate(state, gate);
                continue;
            }

            double[] cumulative = QuantumMath.CumulativeProbabilities(state, gate.TargetQubits);
            Dictionary<int, int> counts = new();

            for (int i = 0; i < shots; i++)
            {
                int outcome = QuantumMath.SampleOutcome(cumulative, random);

                results[next]?.Record(outcome);
                counts[outcome] = counts.TryGetValue(outcome, out int count) ? count + 1 : 1;
            }

            // Smallest group first, and the largest carries on in this loop. Every recursion
            // then at least halves the shots, so at most log2(shots) states wait in memory.
            var groups = counts.OrderBy(g => g.Value).ToArray();

            foreach (var group in groups.Take(groups.Length - 1))
            {
                int[] bits = (int[])classicalBits.Clone();
                Complex[] collapsed = Settle(gate, group.Key, state, bits);

                RunShots(gates, results, next + 1, collapsed, bits, group.Value, random);
            }

            var largest = groups[groups.Length - 1];

            state = Settle(gate, largest.Key, state, classicalBits);
            shots = largest.Value;
        }
    }

    /// <summary>
    /// Runs the remaining gates when all are measurements. One joint sample per shot answers
    /// every one of them, so the state never has to be collapsed. This includes conditional
    /// ones: skipping a measurement does not change the distribution of the others.
    /// </summary>
    private static void SampleMeasurements(Gate[] gates, MeasurementResult?[] results, int first, Complex[] state,
        int[] classicalBits, int shots, IRandomSource random)
    {
        // Highest first, which CumulativeProbabilities is quickest at for a whole register.
        int[] measured = gates.Skip(first).SelectMany(g => g.TargetQubits).Distinct().OrderByDescending(q => q).ToArray();
        double[] cumulative = QuantumMath.CumulativeProbabilities(state, measured);
        int[] bits = new int[classicalBits.Length];

        for (int i = 0; i < shots; i++)
        {
            int sample = QuantumMath.SampleOutcome(cumulative, random);
            int basisState = 0;

            for (int b = 0; b < measured.Length; b++)
                basisState |= ((sample >> (measured.Length - 1 - b)) & 1) << measured[b];

            Array.Copy(classicalBits, bits, bits.Length);

            for (int m = first; m < gates.Length; m++)
            {
                if (!gates[m].ConditionsHold(bits)) continue;

                int outcome = QuantumMath.PackBits(basisState, gates[m].TargetQubits);

                WriteClassicalBits(gates[m], outcome, bits);
                results[m]!.Record(outcome);
            }
        }
    }

    /// <summary>
    /// Runs one recorded gate or measurement on a live circuit, unless its conditions rule it out.
    /// </summary>
    /// <param name="gate">The gate to run.</param>
    /// <param name="state">The state vector, which may be modified in place or replaced.</param>
    /// <param name="classicalBits">Classical bits that conditions read and measurements write.</param>
    /// <param name="random">Source of randomness for measurements.</param>
    internal static void Execute(Gate gate, ref Complex[] state, int[] classicalBits, IRandomSource random)
    {
        if (!gate.ConditionsHold(classicalBits)) return;

        if (gate.GateType is not (GateType.Measure or GateType.Reset))
        {
            state = QuantumMath.ApplyGate(state, gate);
            return;
        }

        double[] cumulative = QuantumMath.CumulativeProbabilities(state, gate.TargetQubits);

        state = Settle(gate, QuantumMath.SampleOutcome(cumulative, random), state, classicalBits);
    }

    /// <summary>
    /// The state after a measurement or reset came out a given way. A measurement also writes
    /// its classical bits. The state passed in is left unchanged.
    /// </summary>
    private static Complex[] Settle(Gate gate, int outcome, Complex[] state, int[] classicalBits)
    {
        Complex[] collapsed = QuantumMath.Collapse(state, gate.TargetQubits, outcome);

        if (gate.GateType == GateType.Measure)
            WriteClassicalBits(gate, outcome, classicalBits);
        else if (outcome == 1)
            collapsed = QuantumMath.ApplySingleQubitGate(collapsed, QuantumGates.X, gate.TargetQubits[0]);

        return collapsed;
    }

    /// <summary>
    /// Stores a measurement's outcome, first measured qubit most significant, in its classical bits.
    /// </summary>
    private static void WriteClassicalBits(Gate gate, int outcome, int[] classicalBits)
    {
        int count = gate.ClassicalBits.Length;

        for (int b = 0; b < count; b++)
            classicalBits[gate.ClassicalBits[b]] = (outcome >> (count - 1 - b)) & 1;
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
