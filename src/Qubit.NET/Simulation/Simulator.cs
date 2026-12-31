using System.Numerics;
using System.Text;
using Qubit.NET.Gates;
using Qubit.NET.Math;
using Qubit.NET.Utilities;
using Qubit.NET.Visualization;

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
    public static IList<MeasurementResult> Run(QuantumCircuit qc, int shots = 1) => RunCircuit(qc, shots, null);

    /// <summary>
    /// Simulates the quantum circuit for a number of shots with errors added to its gates and
    /// measurements. The circuit itself is not changed.
    /// </summary>
    /// <param name="qc">The quantum circuit to simulate.</param>
    /// <param name="shots">The number of times the simulation should be run.</param>
    /// <param name="noise">The errors to add.</param>
    /// <returns>One <see cref="MeasurementResult"/> per measurement, as without noise.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="shots"/> is negative.</exception>
    public static IList<MeasurementResult> Run(QuantumCircuit qc, int shots, NoiseModel noise) =>
        RunCircuit(qc, shots, noise ?? throw new ArgumentNullException(nameof(noise)));

    /// <summary>
    /// The expectation value of a product of Pauli operators at the end of the circuit,
    /// averaged over a number of shots. Use this instead of
    /// <see cref="Visualization.StateInspector.Expectation(QuantumCircuit, string)"/> when the circuit has noise,
    /// measurements or resets, which make every shot end in a different state.
    /// </summary>
    /// <param name="qc">The quantum circuit to simulate.</param>
    /// <param name="paulis">One of I, X, Y or Z per qubit; the last letter acts on qubit 0.</param>
    /// <param name="shots">Number of shots to average over. The error shrinks with its square root.</param>
    /// <param name="noise">
    /// Errors to add, if any. The value is read from the final state, so
    /// <see cref="NoiseModel.ReadoutError"/> only affects measurements within the circuit.
    /// </param>
    /// <returns>A value in [-1, 1].</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="shots"/> is not positive.</exception>
    public static double Expectation(QuantumCircuit qc, string paulis, int shots, NoiseModel? noise = null)
    {
        if (qc is null) throw new ArgumentNullException(nameof(qc));
        if (shots < 1) throw new ArgumentOutOfRangeException(nameof(shots), shots, "At least one shot is required.");

        // Rejects a bad string before simulating anything.
        StateInspector.CheckPaulis(paulis, qc.QubitCount);

        double sum = 0;

        ShotRunner runner = new(NoisyGates(qc, noise), qc.RandomSource, noise?.ReadoutError ?? 0)
        {
            Finished = (state, count) => sum += count * StateInspector.Expectation(state, qc.QubitCount, paulis)
        };

        runner.Run(0, InitialState(qc), new int[qc.ClassicalBitCount], shots);

        return sum / shots;
    }

    private static IList<MeasurementResult> RunCircuit(QuantumCircuit qc, int shots, NoiseModel? noise)
    {
        if (qc is null) throw new ArgumentNullException(nameof(qc));
        if (shots < 0) throw new ArgumentOutOfRangeException(nameof(shots), shots, "Shots cannot be negative.");

        // Nothing after the last measurement can change a result.
        Gate[] gates = Enumerable.Reverse(NoisyGates(qc, noise))
            .SkipWhile(g => g.GateType != GateType.Measure).Reverse().ToArray();

        ShotRunner runner = new(gates, qc.RandomSource, noise?.ReadoutError ?? 0);

        if (gates.Length > 0 && shots > 0) runner.Run(0, InitialState(qc), new int[qc.ClassicalBitCount], shots);

        return runner.Results.OfType<MeasurementResult>().ToList();
    }

    private static Gate[] NoisyGates(QuantumCircuit qc, NoiseModel? noise) =>
        noise is null ? qc.Gates.ToArray() : qc.Gates.SelectMany(noise.AddTo).ToArray();

    private static Complex[] InitialState(QuantumCircuit qc)
    {
        Complex[] state = new Complex[1 << qc.QubitCount];
        state[0] = Complex.One;

        foreach (var init in qc.Initializations)
            state = QuantumMath.InitializeState(state, init.QubitIndex, init.Alpha, init.Beta);

        return state;
    }

    /// <summary>
    /// Runs shots in groups that have had the same random outcomes so far, and so share one
    /// state. A group splits when outcomes differ.
    /// </summary>
    private sealed class ShotRunner(Gate[] gates, IRandomSource random, double readoutError)
    {
        private readonly int _onlyMeasurementsFrom =
            Array.FindLastIndex(gates, g => g.GateType != GateType.Measure) + 1;

        /// <summary>
        /// The result of each gate, null for those that are not measurements. Created up front
        /// so that a conditional measurement skipped in some shot cannot shift the counts of
        /// the ones after it.
        /// </summary>
        public MeasurementResult?[] Results { get; } = gates
            .Select(g => g.GateType == GateType.Measure
                ? new MeasurementResult(new int[1 << g.TargetQubits.Length], g.TargetQubits.Length)
                : null)
            .ToArray();

        /// <summary>Receives every final state and the number of shots that ended in it.</summary>
        public Action<Complex[], int>? Finished { get; set; }

        /// <summary>Runs the gates from <paramref name="next"/> on for one group of shots.</summary>
        /// <param name="next">Index of the first gate still to run.</param>
        /// <param name="state">The group's state, which is overwritten.</param>
        /// <param name="classicalBits">The group's classical bits, which are overwritten.</param>
        /// <param name="shots">Number of shots in the group, at least one.</param>
        public void Run(int next, Complex[] state, int[] classicalBits, int shots)
        {
            for (; next < gates.Length; next++)
            {
                // A single shot is not sampled jointly: it uses one roll per measurement, so
                // the same seed gives the same outcomes as the live circuit.
                if (shots > 1 && next >= _onlyMeasurementsFrom && Finished is null)
                {
                    SampleMeasurements(next, state, classicalBits, shots);
                    return;
                }

                Gate gate = gates[next];

                if (!gate.ConditionsHold(classicalBits)) continue;

                if (gate.Matrix is not null)
                {
                    QuantumMath.ApplyGate(state, gate);
                    continue;
                }

                double[] cumulative = CumulativeOutcomes(gate, state);
                Dictionary<(int Outcome, int Reported), int> counts = new();

                for (int i = 0; i < shots; i++)
                {
                    int outcome = QuantumMath.SampleOutcome(cumulative, random);
                    int reported = outcome;

                    if (Results[next] is { } result)
                    {
                        reported = Misread(outcome, gate.TargetQubits.Length);
                        result.Record(reported);
                    }

                    counts.TryGetValue((outcome, reported), out int count);
                    counts[(outcome, reported)] = count + 1;
                }

                // The last measurement is recorded, and nobody will look at the state.
                if (next == gates.Length - 1 && Finished is null) return;

                // Smallest group first, and the largest carries on in this loop. Every recursion
                // then at least halves the shots, so at most log2(shots) states wait in memory.
                var groups = counts.OrderBy(g => g.Value).ToArray();

                // Measuring every qubit overwrites the whole state, so there is nothing to copy.
                bool overwritten = gate.GateType == GateType.Measure && 1 << gate.TargetQubits.Length == state.Length;

                foreach (var group in groups.Take(groups.Length - 1))
                {
                    Complex[] groupState = overwritten ? new Complex[state.Length] : (Complex[])state.Clone();
                    int[] groupBits = (int[])classicalBits.Clone();

                    Settle(gate, group.Key.Outcome, group.Key.Reported, groupState, groupBits);
                    Run(next + 1, groupState, groupBits, group.Value);
                }

                var largest = groups[groups.Length - 1];

                Settle(gate, largest.Key.Outcome, largest.Key.Reported, state, classicalBits);
                shots = largest.Value;
            }

            Finished?.Invoke(state, shots);
        }

        /// <summary>
        /// Runs the remaining gates when all are measurements. One joint sample per shot answers
        /// every one of them, so the state never has to be collapsed. This includes conditional
        /// ones: skipping a measurement does not change the distribution of the others.
        /// </summary>
        private void SampleMeasurements(int first, Complex[] state, int[] classicalBits, int shots)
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

                    int[] qubits = gates[m].TargetQubits;
                    int reported = Misread(QuantumMath.PackBits(basisState, qubits), qubits.Length);

                    WriteClassicalBits(gates[m], reported, bits);
                    Results[m]!.Record(reported);
                }
            }
        }

        /// <summary>The outcome as reported, with each bit wrong with the readout error's probability.</summary>
        private int Misread(int outcome, int bitCount)
        {
            if (readoutError == 0) return outcome;   // uses no randomness, unlike the loop

            for (int b = 0; b < bitCount; b++)
            {
                if (random.NextDouble() < readoutError) outcome ^= 1 << b;
            }

            return outcome;
        }
    }

    /// <summary>
    /// Runs one recorded gate or measurement on a live circuit, unless its conditions rule it out.
    /// </summary>
    /// <param name="gate">The gate to run.</param>
    /// <param name="state">The state vector, modified in place.</param>
    /// <param name="classicalBits">Classical bits that conditions read and measurements write.</param>
    /// <param name="random">Source of randomness for measurements, resets and noise.</param>
    internal static void Execute(Gate gate, Complex[] state, int[] classicalBits, IRandomSource random)
    {
        if (!gate.ConditionsHold(classicalBits)) return;

        if (gate.Matrix is not null)
        {
            QuantumMath.ApplyGate(state, gate);
            return;
        }

        int outcome = QuantumMath.SampleOutcome(CumulativeOutcomes(gate, state), random);

        Settle(gate, outcome, outcome, state, classicalBits);
    }

    /// <summary>
    /// Running totals of the probability of each outcome of a random step. For noise, outcome 0
    /// is the one where no error happens.
    /// </summary>
    private static double[] CumulativeOutcomes(Gate gate, Complex[] state)
    {
        double p = gate.Parameters.FirstOrDefault();

        return gate.GateType switch
        {
            GateType.BitFlip or GateType.PhaseFlip => [1 - p, 1],
            GateType.Depolarize => [1 - p, 1 - p * 2 / 3, 1 - p / 3, 1],
            GateType.AmplitudeDamp => [1 - p * ProbabilityOfOne(state, gate), 1],
            _ => QuantumMath.CumulativeProbabilities(state, gate.TargetQubits)
        };
    }

    private static double ProbabilityOfOne(Complex[] state, Gate gate)
    {
        double[] cumulative = QuantumMath.CumulativeProbabilities(state, gate.TargetQubits);

        return (cumulative[1] - cumulative[0]) / cumulative[1];
    }

    /// <summary>
    /// Updates the state, in place, once a random step came out a given way. A measurement also
    /// writes the reported outcome to its classical bits.
    /// </summary>
    private static void Settle(Gate gate, int outcome, int reported, Complex[] state, int[] classicalBits)
    {
        int qubit = gate.TargetQubits[0];

        switch (gate.GateType)
        {
            case GateType.Measure:
                QuantumMath.Collapse(state, gate.TargetQubits, outcome);
                WriteClassicalBits(gate, reported, classicalBits);
                break;

            case GateType.Reset:
                QuantumMath.Collapse(state, gate.TargetQubits, outcome);
                if (outcome == 1) QuantumMath.ApplySingleQubitGate(state, QuantumGates.X, qubit);
                break;

            case GateType.AmplitudeDamp when outcome == 0:
                // Seeing no decay still makes |1> less likely.
                double kept = System.Math.Sqrt(1 - gate.Parameters[0] * ProbabilityOfOne(state, gate));
                double one = System.Math.Sqrt(1 - gate.Parameters[0]);
                QuantumMath.ApplySingleQubitGate(state, new Complex[,] { { 1 / kept, 0 }, { 0, one / kept } }, qubit);
                break;

            case GateType.AmplitudeDamp:
                QuantumMath.Collapse(state, gate.TargetQubits, 1);
                QuantumMath.ApplySingleQubitGate(state, QuantumGates.X, qubit);
                break;

            default:
                if (outcome == 0) break;

                Complex[,] error = gate.GateType switch
                {
                    GateType.BitFlip => QuantumGates.X,
                    GateType.PhaseFlip => QuantumGates.Z,
                    _ => outcome switch { 1 => QuantumGates.X, 2 => QuantumGates.Y, _ => QuantumGates.Z }
                };
                QuantumMath.ApplySingleQubitGate(state, error, qubit);
                break;
        }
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
