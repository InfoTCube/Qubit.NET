using System.Numerics;
using Qubit.NET;
using Qubit.NET.Circuits;
using Qubit.NET.Export;
using Qubit.NET.Gates;
using Qubit.NET.Simulation;
using Qubit.NET.Visualization;
using static QubitNet.Tests.Amplitudes;

namespace QubitNet.Tests;

/// <summary>
/// Bugs fixed and features added in 1.2.0.
/// </summary>
public class Release120Tests
{
    private const int Shots = 20000;
    private const double Error = 0.03; // over four standard deviations of any average below

    // ---- noise

    private static QuantumCircuit Prepared(int seed, Action<QuantumCircuit> prepare)
    {
        QuantumCircuit qc = new(1) { RandomSource = new SeededRandomSource(seed) };
        prepare(qc);
        return qc;
    }

    [Fact]
    public void Noise_channels_shrink_the_bloch_vector_as_theory_says()
    {
        const double p = 0.3;

        Action<QuantumCircuit> zero = _ => { }, one = c => c.X(0), plus = c => c.H(0);

        // (state, channel, observable, exact value)
        (Action<QuantumCircuit>, Action<QuantumCircuit>, string, double)[] cases =
        [
            (zero, c => c.BitFlip(0, p), "Z", 1 - 2 * p),
            (plus, c => c.BitFlip(0, p), "X", 1),
            (zero, c => c.PhaseFlip(0, p), "Z", 1),
            (plus, c => c.PhaseFlip(0, p), "X", 1 - 2 * p),
            (zero, c => c.Depolarize(0, p), "Z", 1 - 4 * p / 3),
            (plus, c => c.Depolarize(0, p), "X", 1 - 4 * p / 3),
            (c => { c.H(0); c.S(0); }, c => c.Depolarize(0, p), "Y", 1 - 4 * p / 3),
            (zero, c => c.AmplitudeDamp(0, p), "Z", 1),
            (one, c => c.AmplitudeDamp(0, p), "Z", 2 * p - 1),
            (plus, c => c.AmplitudeDamp(0, p), "Z", p),
            (plus, c => c.AmplitudeDamp(0, p), "X", Math.Sqrt(1 - p))
        ];

        for (int i = 0; i < cases.Length; i++)
        {
            var (prepare, channel, pauli, exact) = cases[i];
            double actual = Simulator.Expectation(Prepared(i, prepare + channel), pauli, Shots);

            Assert.True(Math.Abs(actual - exact) < Error, $"case {i}: expected {exact}, got {actual}");
        }
    }

    [Fact]
    public void Certain_and_impossible_noise()
    {
        QuantumCircuit qc = new(2);
        qc.BitFlip(0, 1);
        qc.BitFlip(1, 0);
        AssertState(qc, 0, 1, 0, 0);

        qc.AmplitudeDamp(0, 1);
        AssertState(qc, 1, 0, 0, 0);

        Assert.Throws<ArgumentOutOfRangeException>(() => qc.BitFlip(0, 1.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => qc.Depolarize(0, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NoiseModel { ReadoutError = -0.1 });
    }

    [Fact]
    public void Noise_model_adds_errors_to_both_qubits_of_a_gate_and_leaves_the_circuit_alone()
    {
        QuantumCircuit qc = new(3) { RandomSource = new SeededRandomSource(1) };
        qc.CNOT(0, 1);
        qc.Measure();

        Assert.Equal("011", Simulator.Run(qc, 50, new NoiseModel { BitFlip = 1 })[0].MostFrequent);
        Assert.Equal(50, Simulator.Run(qc, 50)[0].Counts["000"]);
    }

    [Fact]
    public void Noise_after_a_conditional_gate_is_conditional()
    {
        QuantumCircuit qc = new(2);
        qc.When(0, 1, c => c.X(1)); // never runs, so neither does its noise
        qc.Measure();

        Assert.Equal(50, Simulator.Run(qc, 50, new NoiseModel { BitFlip = 1 })[0].Counts["00"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Readout_error_changes_the_report_but_not_the_qubit(bool gatesInBetween)
    {
        QuantumCircuit qc = new(2) { RandomSource = new SeededRandomSource(3) };
        qc.MeasureInto(0, 0);
        if (gatesInBetween) qc.When(0, 1, c => c.X(1)); // fires on the wrong report
        qc.MeasureInto(1, 1);

        var results = Simulator.Run(qc, Shots, new NoiseModel { ReadoutError = 0.1 });

        Assert.Equal(0.1, results[0].Probability("1"), Error);
        Assert.Equal(gatesInBetween ? 0.18 : 0.1, results[1].Probability("1"), Error);

        // The report is always wrong here, yet the qubit still reads |0>.
        Assert.Equal(1, Simulator.Expectation(qc, "IZ", 10, new NoiseModel { ReadoutError = 1 }), 9);
    }

    [Fact]
    public void One_noisy_shot_matches_the_live_circuit_with_the_same_seed()
    {
        for (int seed = 0; seed < 100; seed++)
        {
            QuantumCircuit qc = new(3) { RandomSource = new SeededRandomSource(seed) };
            qc.H(0);
            qc.Depolarize(0, 0.5);
            qc.CNOT(0, 1);
            qc.AmplitudeDamp(1, 0.4);
            qc.Ry(2, 1);
            qc.PhaseFlip(2, 0.5);
            qc.H(2);
            string live = qc.Measure();

            qc.RandomSource = new SeededRandomSource(seed);
            Assert.Equal(live, Simulator.Run(qc)[0].MostFrequent);
        }
    }

    [Fact]
    public void Averaged_expectation_is_exact_without_randomness()
    {
        Assert.Equal(-1, Simulator.Expectation(BellStates.PhiPlus(), "YY", 100), 9);
        Assert.Throws<ArgumentException>(() => Simulator.Expectation(BellStates.PhiPlus(), "Y", 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => Simulator.Expectation(BellStates.PhiPlus(), "YY", 0));
    }

    [Fact]
    public void Noise_is_drawn_but_cannot_be_exported_or_inverted()
    {
        QuantumCircuit qc = new(1);
        qc.Depolarize(0, 0.1);

        Assert.Contains("[DP]", qc.ToDiagram());
        Assert.Throws<NotSupportedException>(() => qc.ToQasm());
        Assert.Throws<InvalidOperationException>(() => qc.Inverse());
    }

    // ---- in place, on both sides of the size where work is split between threads

    [Theory]
    [InlineData(5)]
    [InlineData(17)]
    public void Multi_qubit_gates_match_the_gates_they_are_made_of(int qubits)
    {
        QuantumCircuit direct = Scrambled(qubits), built = Scrambled(qubits);

        direct.SWAP(1, 4);
        built.CNOT(1, 4); built.CNOT(4, 1); built.CNOT(1, 4);

        direct.Fredkin(3, 0, 2);
        built.CNOT(2, 0); built.Toffoli(3, 0, 2); built.CNOT(2, 0);

        // The first listed qubit is the matrix's most significant.
        direct.Custom(Kronecker(QuantumGates.Ry(0.3), Kronecker(QuantumGates.H, QuantumGates.Rx(1.1))), 4, 0, 2);
        built.Ry(4, 0.3); built.H(0); built.Rx(2, 1.1);

        AssertState(direct, built.StateVector);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(17)]
    public void Partial_measurement_keeps_only_the_matching_amplitudes(int qubits)
    {
        QuantumCircuit qc = Scrambled(qubits);
        Complex[] before = (Complex[])qc.StateVector.Clone();

        string outcome = qc.Measure(3, 1);

        bool Matches(int i) => (i >> 3 & 1) == outcome[0] - '0' && (i >> 1 & 1) == outcome[1] - '0';
        double norm = Math.Sqrt(before.Where((_, i) => Matches(i)).Sum(a => a.Magnitude * a.Magnitude));

        AssertState(qc, before.Select((a, i) => Matches(i) ? a / norm : Complex.Zero).ToArray());
    }

    private static QuantumCircuit Scrambled(int qubits)
    {
        QuantumCircuit qc = new(qubits) { RandomSource = new SeededRandomSource(5) };

        for (int q = 0; q < qubits; q++) qc.U3(q, 0.4 + q, 0.2 * q, 0.7);
        for (int q = 1; q < qubits; q++) qc.CRy(q - 1, q, 0.9);

        return qc;
    }

    private static Complex[,] Kronecker(Complex[,] a, Complex[,] b)
    {
        int n = a.GetLength(0), m = b.GetLength(0);
        Complex[,] result = new Complex[n * m, n * m];

        for (int i = 0; i < n * m; i++)
        for (int j = 0; j < n * m; j++)
            result[i, j] = a[i / m, j / m] * b[i % m, j % m];

        return result;
    }

    // ---- fixes

    [Fact]
    public void Conditions_that_could_never_hold_and_conditional_full_resets_are_rejected()
    {
        QuantumCircuit qc = new(2);

        Assert.Throws<ArgumentOutOfRangeException>(() => qc.When(0, 2, c => c.X(0)));
        Assert.Throws<InvalidOperationException>(() => qc.When(0, 0, c => c.Reset()));
    }

    [Fact]
    public void Probability_rejects_outcomes_the_measurement_cannot_have()
    {
        QuantumCircuit qc = new(2);
        qc.Measure();
        MeasurementResult result = Simulator.Run(qc, 5)[0];

        Assert.Equal(0, result.Probability("01"));
        Assert.Throws<ArgumentException>(() => result.Probability("0"));
        Assert.Throws<ArgumentException>(() => result.Probability("0x"));
    }

    [Fact]
    public void Diagrams_stay_aligned_past_ten_qubits()
    {
        QuantumCircuit qc = new(12);
        qc.CNOT(8, 11);

        string[] lines = qc.ToDiagram().Split('\n');
        int control = lines.Single(l => l.StartsWith("q8 ")).IndexOf('@');

        Assert.Equal('+', lines.Single(l => l.StartsWith("q11 "))[control]);
        Assert.Equal('|', lines[1][control]);
    }

    [Fact]
    public void State_strings_are_unambiguous()
    {
        QuantumCircuit phase = new(1);
        phase.H(0);
        phase.T(0);
        Assert.Equal("0.7071|0> + (0.5 + 0.5i)|1>", phase.ToString());

        QuantumCircuit small = new(1);
        small.Ry(0, 4e-5);
        Assert.Equal("|0> + 2E-5|1>", small.ToString());
    }

    [Fact]
    public void Null_arguments_are_named()
    {
        QuantumCircuit qc = new(1);

        Assert.Throws<ArgumentNullException>(() => qc.Measure(null!));
        Assert.Throws<ArgumentNullException>(() => qc.Custom(null!, 0));
        Assert.Throws<ArgumentNullException>(() => qc.RandomSource = null!);
        Assert.Throws<ArgumentNullException>(() => new QuantumCircuit(null!));
        Assert.Throws<ArgumentNullException>(() => Simulator.Run(null!));
        Assert.Throws<ArgumentNullException>(() => Simulator.Run(qc, 1, null!));
    }
}
