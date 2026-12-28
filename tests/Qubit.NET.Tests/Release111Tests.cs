using System.Numerics;
using Qubit.NET;
using Qubit.NET.Circuits;
using Qubit.NET.Export;
using Qubit.NET.Simulation;
using Qubit.NET.Utilities;
using Qubit.NET.Visualization;
using static QubitNet.Tests.Amplitudes;

namespace QubitNet.Tests;

/// <summary>
/// Features added in 1.1.1.
/// </summary>
public class Release111Tests
{
    [Fact]
    public void Expectation_matches_applying_the_operators()
    {
        Random random = new(4);

        for (int trial = 0; trial < 100; trial++)
        {
            QuantumCircuit qc = new(4);

            for (int layer = 0; layer < 3; layer++)
            for (int q = 0; q < 4; q++)
            {
                qc.U3(q, random.NextDouble() * 6, random.NextDouble() * 6, random.NextDouble() * 6);
                qc.CNOT(q, (q + 1) % 4);
            }

            string paulis = string.Concat(Enumerable.Range(0, 4).Select(_ => "IXYZ"[random.Next(4)]));
            QuantumCircuit applied = new(qc);

            for (int q = 0; q < 4; q++)
            {
                char pauli = paulis[3 - q]; // the last letter acts on qubit 0
                if (pauli == 'X') applied.X(q);
                if (pauli == 'Y') applied.Y(q);
                if (pauli == 'Z') applied.Z(q);
            }

            Complex overlap = Complex.Zero;
            for (int i = 0; i < 16; i++)
                overlap += Complex.Conjugate(qc.StateVector[i]) * applied.StateVector[i];

            Assert.Equal(overlap.Real, qc.Expectation(paulis), 9);
        }
    }

    [Fact]
    public void Expectation_known_values_and_bad_input()
    {
        QuantumCircuit bell = BellStates.PhiPlus();

        Assert.Equal(1, bell.Expectation("ZZ"), 9);
        Assert.Equal(1, bell.Expectation("XX"), 9);
        Assert.Equal(-1, bell.Expectation("YY"), 9);
        Assert.Equal(0, bell.Expectation("IZ"), 9);

        Assert.Throws<ArgumentException>(() => bell.Expectation("Z"));
        Assert.Throws<ArgumentException>(() => bell.Expectation("ZA"));
    }

    [Fact]
    public void Reset_returns_one_qubit_to_zero_and_collapses_its_partner()
    {
        for (int seed = 0; seed < 20; seed++)
        {
            QuantumCircuit qc = new(2) { RandomSource = new SeededRandomSource(seed) };
            qc.H(0);
            qc.CNOT(0, 1);
            qc.Reset(0);

            Assert.Equal(0, qc.QubitProbability(0), 9);
            Assert.Equal(1, Math.Abs(qc.Expectation("ZI")), 9);
            AssertNormalized(qc);
        }
    }

    [Fact]
    public void Reset_is_replayed_for_every_shot()
    {
        QuantumCircuit qc = new(2) { RandomSource = new SeededRandomSource(1) };
        qc.H(0);
        qc.CNOT(0, 1);
        qc.Reset(0);
        qc.Measure();

        var counts = Simulator.Run(qc, 2000)[0].Counts;

        Assert.Equal(2000, counts["00"] + counts["10"]);
        Assert.InRange(counts["10"], 900, 1100);
    }

    [Fact]
    public void Reset_is_drawn_exported_and_conditional_but_not_invertible()
    {
        QuantumCircuit qc = new(2);
        qc.X(1);
        qc.MeasureInto(0, 0);
        qc.When(0, 1, c => c.Reset(1)); // bit 0 is 0, so this is skipped
        Assert.Equal(1, qc.QubitProbability(1), 9);

        qc.When(0, 0, c => c.Reset(1));
        Assert.Equal(0, qc.QubitProbability(1), 9);

        Assert.Contains("[|0>]", qc.ToDiagram());
        Assert.Contains("if (c0==1) reset q[1];", qc.ToQasm());

        QuantumCircuit reset = new(1);
        reset.Reset(0);
        Assert.Throws<InvalidOperationException>(() => reset.Inverse());
        Assert.Throws<QubitIndexOutOfRangeException>(() => reset.Reset(1));
    }
}
