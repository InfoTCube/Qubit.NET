using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Qubit.NET;
using Qubit.NET.Circuits;
using Qubit.NET.Export;
using Qubit.NET.Gates;
using Qubit.NET.Simulation;
using Qubit.NET.Utilities;
using Qubit.NET.Visualization;
using static QubitNet.Tests.Amplitudes;

namespace QubitNet.Tests;

/// <summary>
/// Bugs fixed and features added in 1.1.0.
/// </summary>
public class Release110Tests
{
    // ---- When

    public static TheoryData<string> ConditionalBodies => new(Bodies.Keys);

    private static readonly Dictionary<string, Action<QuantumCircuit>> Bodies = new()
    {
        ["SWAP"] = c => c.SWAP(1, 2),
        ["Toffoli"] = c => c.Toffoli(0, 1, 2),
        ["Fredkin"] = c => c.Fredkin(0, 1, 2),
        ["Custom"] = c => c.Custom(QuantumGates.X, 2),
        ["MCZ"] = c => c.MCZ([0, 1, 2], 3),
        ["MCX"] = c => c.MCX([0, 1, 4], 2),
        ["Append"] = c => { QuantumCircuit x = new(1); x.X(0); c.Append(x); },
    };

    [Theory]
    [MemberData(nameof(ConditionalBodies))]
    public void When_controls_every_kind_of_gate(string name)
    {
        foreach (bool holds in new[] { false, true })
        {
            QuantumCircuit Prepared()
            {
                QuantumCircuit c = new(6);
                foreach (int q in new[] { 0, 1, 4 }) c.X(q);
                c.H(3);
                if (holds) c.X(5);
                c.MeasureInto(5, 5);
                return c;
            }

            QuantumCircuit expected = Prepared();
            if (holds) Bodies[name](expected);

            QuantumCircuit actual = Prepared();
            actual.When(5, 1, Bodies[name]);

            AssertState(actual, expected.StateVector);
        }
    }

    [Fact]
    public void Skipped_measurements_do_not_measure()
    {
        QuantumCircuit qc = new(2);
        qc.H(1);
        qc.When(0, 1, c =>
        {
            Assert.Equal(0, c.MeasureInto(1, 1));
            Assert.Equal("00", c.Measure());
        });

        AssertState(qc, InvSqrt2, 0, InvSqrt2, 0);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Nested_When_needs_every_condition(bool outer, bool inner)
    {
        QuantumCircuit qc = new(3);
        if (outer) qc.X(0);
        if (inner) qc.X(1);
        qc.MeasureInto(0, 0);
        qc.MeasureInto(1, 1);
        qc.When(0, 1, c => c.When(1, 1, i => i.X(2)));

        Assert.Equal(outer && inner ? 1 : 0, qc.QubitProbability(2), 9);
    }

    [Fact]
    public void Conditions_before_any_measurement_are_simulated()
    {
        QuantumCircuit qc = new(2);
        qc.When(0, 1, c => c.X(1));   // no bit is set yet, so this never runs
        qc.Measure();

        Assert.Equal("00", Simulator.Run(qc, 5)[0].MostFrequent);
    }

    [Fact]
    public void A_skipped_measurement_does_not_shift_later_results()
    {
        QuantumCircuit qc = new(3) { RandomSource = new PseudoRandomSource(1) };
        qc.H(0);
        qc.X(2);
        qc.MeasureInto(0, 0);
        qc.When(0, 1, c => c.MeasureInto(1, 1));
        qc.MeasureInto(2, 2);

        var results = Simulator.Run(qc, 200);

        Assert.Equal(3, results.Count);
        Assert.Equal(results[0].Counts["1"], results[1].Shots);
        Assert.Equal(200, results[2].Counts["1"]);
    }

    // ---- live against simulated

    [Fact]
    public void Live_and_simulated_runs_agree_on_random_circuits()
    {
        for (int seed = 0; seed < 300; seed++)
        {
            Random random = new(seed);
            QuantumCircuit qc = new(4) { RandomSource = new PseudoRandomSource(seed) };
            List<string> live = [];

            for (int q = 0; q < 4; q++)
            {
                if (random.Next(3) == 0) qc.Initialize(q, (State)random.Next(4));
            }

            for (int i = 0; i < 25; i++)
            {
                int[] q = Shuffled(4, random);

                void Step(QuantumCircuit c)
                {
                    if (random.Next(4) != 0) RandomGate(c, random);
                    else if (random.Next(4) == 0) c.Reset(q[0]);
                    else live.Add(random.Next(2) == 0
                        ? c.MeasureInto(q[0], q[1]).ToString()
                        : c.Measure(q.Take(random.Next(1, 5)).ToArray()));
                }

                if (random.Next(3) != 0)
                {
                    Step(qc);
                    continue;
                }

                int bit = random.Next(4), value = random.Next(2);
                bool holds = qc.ClassicalBit(bit) == value;
                int before = live.Count;

                // A skipped measurement returns stale bits live but records no simulated shot.
                qc.When(bit, value, Step);
                if (!holds && live.Count > before) live[before] = "skipped";
            }

            live.Add(qc.Measure());

            // The same seed gives a one-shot simulation the same rolls the live run had.
            qc.RandomSource = new PseudoRandomSource(seed);
            var simulated = Simulator.Run(qc).Select(r => r.MostFrequent ?? "skipped");

            Assert.True(live.SequenceEqual(simulated), $"seed {seed}:\n{qc.ToDiagram()}");
        }
    }

    [Fact]
    public void Measuring_every_qubit_by_name_keeps_the_listed_order()
    {
        QuantumCircuit qc = new(2);
        qc.X(0);

        Assert.Equal("10", qc.Measure(0, 1));
        Assert.Equal("10", Simulator.Run(qc, 5)[0].MostFrequent);
    }

    [Fact]
    public void Initializing_after_a_measurement_or_conditionally_is_rejected()
    {
        QuantumCircuit measured = new(2);
        measured.Measure(1);
        Assert.Throws<InvalidOperationException>(() => measured.Initialize(1, State.One));

        QuantumCircuit skipped = new(2);
        skipped.When(0, 1, c => c.X(1));
        Assert.Throws<InvalidOperationException>(() => skipped.Initialize(1, State.One));
        Assert.Throws<InvalidOperationException>(() => skipped.When(0, 0, c => c.Initialize(0, State.One)));
    }

    // ---- sampling

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    public void Extreme_rolls_never_pick_an_impossible_outcome(double roll)
    {
        for (int basis = 0; basis < 4; basis++)
        {
            QuantumCircuit qc = new(2) { RandomSource = new FixedRandomSource(roll) };
            if ((basis & 1) != 0) qc.X(0);
            if ((basis & 2) != 0) qc.X(1);
            qc.H(0); qc.H(0);   // leaves rounding noise behind

            Assert.Equal((basis & 1).ToString(), new QuantumCircuit(qc).Measure(0));
            Assert.Equal(Convert.ToString(basis, 2).PadLeft(2, '0'), qc.Measure());
            AssertNormalized(qc);
        }
    }

    [Fact]
    public void A_seed_reproduces_a_run()
    {
        QuantumCircuit qc = new(3);
        for (int q = 0; q < 3; q++) qc.H(q);
        qc.Measure();

        string Run(int seed)
        {
            qc.RandomSource = new PseudoRandomSource(seed);
            return Simulator.Run(qc, 200)[0].ToString();
        }

        Assert.Equal(Run(1), Run(1));
        Assert.NotEqual(Run(1), Run(2));
    }

    // ---- recording

    [Fact]
    public void A_rejected_gate_is_not_recorded()
    {
        QuantumCircuit qc = new(3);
        string empty = qc.ToQasm();

        Assert.Throws<ArgumentException>(() => qc.SWAP(0, 0));
        Assert.Throws<ArgumentException>(() => qc.Fredkin(0, 1, 1));
        Assert.Throws<ArgumentException>(() => qc.MCX([0, 1, 1], 2));
        Assert.Throws<ArgumentException>(() => qc.MCX([], 2));
        Assert.Throws<ArgumentException>(() => qc.MCZ([], 2));

        Assert.Equal(empty, qc.ToQasm());
    }

    [Fact]
    public void Custom_copies_the_arrays_it_is_given()
    {
        Complex[,] matrix = QuantumGates.X;
        int[] qubits = [0];
        QuantumCircuit qc = new(2);
        qc.Custom(matrix, qubits);
        qc.Measure();

        (matrix[0, 0], matrix[0, 1], matrix[1, 0], matrix[1, 1]) = (1, 0, 0, 1);
        qubits[0] = 1;

        Assert.Equal("01", Simulator.Run(qc)[0].MostFrequent);
    }

    // ---- QFT, inverse, append

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void QFT_matches_the_discrete_Fourier_transform(int n)
    {
        QuantumCircuit qc = RandomCircuit(n, 7);
        Complex[] input = (Complex[])qc.StateVector.Clone();
        int size = input.Length;

        qc.QFT();

        AssertState(qc, Enumerable.Range(0, size).Select(y => input
            .Select((a, x) => a * Complex.FromPolarCoordinates(1 / Math.Sqrt(size), 2 * Math.PI * x * y / size))
            .Aggregate(Complex.Add)).ToArray());
    }

    [Fact]
    public void Appending_the_inverse_undoes_a_circuit_exactly()
    {
        for (int seed = 0; seed < 100; seed++)
        {
            QuantumCircuit qc = RandomCircuit(4, seed);
            qc.Append(qc.Inverse());

            Complex[] zero = new Complex[16];
            zero[0] = 1;
            AssertState(qc, zero);
        }
    }

    [Fact]
    public void Inverse_and_Append_build_phase_estimation()
    {
        // Counting qubits 0-3 read the phase of P(2*pi*5/16) acting on |1>, which is 5/16.
        QuantumCircuit qc = new(5);
        qc.X(4);
        for (int q = 0; q < 4; q++)
        {
            qc.H(q);
            qc.CP(q, 4, 2 * Math.PI * 5 / 16 * (1 << q));
        }

        QuantumCircuit qft = new(4);
        qft.QFT();
        qc.Append(qft.Inverse());

        Assert.Equal("0101", qc.Measure(3, 2, 1, 0));
    }

    [Fact]
    public void Append_and_Inverse_reject_what_they_cannot_do()
    {
        QuantumCircuit measured = new(1);
        measured.Measure();
        QuantumCircuit initialized = new(1);
        initialized.Initialize(0, State.Plus);
        QuantumCircuit used = new(1);
        used.X(0);

        Assert.Throws<InvalidOperationException>(() => measured.Inverse());
        Assert.Throws<InvalidOperationException>(() => initialized.Inverse());
        Assert.Throws<InvalidOperationException>(() => used.Append(initialized));
        Assert.Throws<ArgumentException>(() => used.Append(new QuantumCircuit(2)));

        QuantumCircuit fresh = new(2);
        fresh.Append(initialized);
        AssertState(fresh, InvSqrt2, InvSqrt2, 0, 0);
    }

    // ---- multi-controlled gates

    [Fact]
    public void Multi_controlled_gates_act_only_when_every_control_is_set()
    {
        for (int controls = 1; controls <= 4; controls++)
        for (int basis = 0; basis < 32; basis++)
        {
            int[] c = Enumerable.Range(0, controls).ToArray();
            bool all = (basis & ((1 << controls) - 1)) == (1 << controls) - 1;

            QuantumCircuit x = Basis(basis), z = Basis(basis);
            x.MCX(c, 4);
            z.MCZ(c, 4);

            Assert.Equal(Complex.One, x.StateVector[all ? basis ^ 16 : basis]);
            Assert.Equal(all && basis >= 16 ? -Complex.One : Complex.One, z.StateVector[basis]);
        }

        static QuantumCircuit Basis(int bits)
        {
            QuantumCircuit qc = new(5);
            for (int q = 0; q < 5; q++) if ((bits >> q & 1) != 0) qc.X(q);
            return qc;
        }
    }

    // ---- entropy

    [Fact]
    public void Entanglement_entropy_of_known_states()
    {
        Assert.Equal(0, new QuantumCircuit(2).EntanglementEntropy(0), 9);
        Assert.Equal(1, BellStates.PhiPlus().EntanglementEntropy(0), 9);

        // Two Bell pairs, 0-2 and 1-3.
        QuantumCircuit pairs = new(4);
        pairs.H(0); pairs.CNOT(0, 2);
        pairs.H(1); pairs.CNOT(1, 3);

        Assert.Equal(2, pairs.EntanglementEntropy(0, 1), 9);
        Assert.Equal(0, pairs.EntanglementEntropy(0, 2), 9);
        Assert.Equal(1, pairs.EntanglementEntropy(3, 0, 2), 9);
        Assert.Equal(0, pairs.EntanglementEntropy(0, 1, 2, 3), 9);

        // cos|00> + sin|11> has eigenvalues cos^2 and sin^2.
        QuantumCircuit partial = new(2);
        partial.Ry(0, 0.8); partial.CNOT(0, 1);
        double p = Math.Pow(Math.Cos(0.4), 2);
        Assert.Equal(-p * Math.Log(p, 2) - (1 - p) * Math.Log(1 - p, 2), partial.EntanglementEntropy(1), 9);

        Assert.Throws<ArgumentException>(() => pairs.EntanglementEntropy());
        Assert.Throws<ArgumentException>(() => pairs.EntanglementEntropy(1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => pairs.EntanglementEntropy(4));
    }

    [Fact]
    public void Entanglement_entropy_ignores_local_gates()
    {
        for (int seed = 0; seed < 50; seed++)
        {
            QuantumCircuit qc = RandomCircuit(4, seed);
            double before = qc.EntanglementEntropy(1, 3);

            qc.Custom(UnitaryOf(seed), 3, 1);
            qc.CRy(0, 2, 1.1);

            Assert.Equal(before, qc.EntanglementEntropy(3, 1), 8);
            Assert.Equal(before, qc.EntanglementEntropy(0, 2), 8);
        }

        static Complex[,] UnitaryOf(int seed)
        {
            Complex[,] u = new Complex[4, 4];
            for (int column = 0; column < 4; column++)
            {
                QuantumCircuit qc = new(2);
                if ((column & 1) != 0) qc.X(0);
                if ((column & 2) != 0) qc.X(1);
                Random random = new(seed);
                for (int i = 0; i < 6; i++)
                {
                    qc.U3(i % 2, random.NextDouble(), random.NextDouble(), random.NextDouble());
                    qc.CNOT(i % 2, 1 - i % 2);
                }
                for (int row = 0; row < 4; row++) u[row, column] = qc.StateVector[row];
            }
            return u;
        }
    }

    // ---- diagrams

    [Fact]
    public void A_conditional_gate_is_drawn_after_whichever_qubit_set_its_bit()
    {
        QuantumCircuit qc = new(2);
        qc.MeasureInto(0, 1);
        qc.When(1, 1, c => c.X(1));
        qc.MeasureInto(0, 1);

        string[] lines = qc.ToDiagram().Split('\n');
        string q0 = lines.First(l => l.StartsWith("q0")), q1 = lines.First(l => l.StartsWith("q1"));
        int gate = q1.IndexOf("[X]", StringComparison.Ordinal);

        Assert.True(q0.IndexOf("[M]", StringComparison.Ordinal) < gate, qc.ToDiagram());
        Assert.True(q0.LastIndexOf("[M]", StringComparison.Ordinal) > gate, qc.ToDiagram());
    }

    [Fact]
    public void Wires_stay_aligned_on_random_circuits()
    {
        for (int seed = 0; seed < 200; seed++)
        {
            string[] wires = RandomCircuit(5, seed).ToDiagram().Split('\n')
                .Where(l => l.StartsWith("q")).Select(l => l.TrimEnd()).ToArray();

            Assert.Equal(5, wires.Length);
            Assert.True(wires.All(w => w.Length == wires[0].Length), $"seed {seed}:\n{string.Join("\n", wires)}");
        }
    }

    // ---- QASM

    [Fact]
    public void Exported_circuits_prepare_the_same_state()
    {
        for (int seed = 0; seed < 100; seed++)
        {
            QuantumCircuit qc = new(5);
            qc.Initialize(0, new Complex(0, 0.6), new Complex(0.48, -0.64));
            qc.Initialize(1, State.Minus);
            qc.Append(RandomCircuit(5, seed));

            Complex[] read = ReadQasm(qc.ToQasm(), 5).StateVector;
            Complex overlap = qc.StateVector.Zip(read, (a, b) => Complex.Conjugate(a) * b).Aggregate(Complex.Add);

            Assert.Equal(1, overlap.Magnitude, 9);   // equal up to global phase
        }
    }

    [Fact]
    public void Conditional_circuits_export_one_register_per_bit()
    {
        QuantumCircuit qc = new(4);
        qc.MeasureInto(0, 1);
        qc.When(1, 1, c => { c.MCX([0, 1, 2], 3); c.Measure(1, 2); });

        string[] lines = qc.ToQasm().Split('\n').Select(l => l.Trim()).ToArray();

        Assert.Contains("creg c1[1];", lines);
        Assert.Contains("measure q[0] -> c1[0];", lines);
        Assert.All(lines.Where(l => Regex.IsMatch(l, "^(h|cx|u1)")), l => Assert.Fail($"unconditional: {l}"));

        // Overwriting c1 must come last, or it would change the other measurement's condition.
        Assert.Equal("if (c1==1) measure q[1] -> c1[0];", lines.Last(l => l.Length > 0));
    }

    [Fact]
    public void Qasm_reports_what_it_cannot_express()
    {
        QuantumCircuit nested = new(3);
        nested.When(0, 1, c => c.When(1, 1, i => i.X(2)));
        Assert.Throws<NotSupportedException>(() => nested.ToQasm());

        QuantumCircuit wide = new(12);
        wide.MCZ(Enumerable.Range(0, 11).ToArray(), 11);
        Assert.Throws<NotSupportedException>(() => wide.ToQasm());
    }

    // ---- helpers

    private static int[] Shuffled(int n, Random random) =>
        Enumerable.Range(0, n).OrderBy(_ => random.Next()).ToArray();

    private static QuantumCircuit RandomCircuit(int qubits, int seed)
    {
        Random random = new(seed);
        QuantumCircuit qc = new(qubits);
        for (int i = 0; i < 40; i++) RandomGate(qc, random);
        return qc;
    }

    /// <summary>Applies one random named gate, using as many qubits as the circuit has.</summary>
    private static void RandomGate(QuantumCircuit c, Random random)
    {
        int[] q = Shuffled(c.QubitCount, random);
        double a = random.NextDouble() * 6 - 3, b = random.NextDouble() * 6 - 3, d = random.NextDouble() * 6 - 3;

        switch (random.Next(c.QubitCount switch { 1 => 16, 2 => 26, 3 => 29, _ => 31 }))
        {
            case 0: c.I(q[0]); break;
            case 1: c.H(q[0]); break;
            case 2: c.X(q[0]); break;
            case 3: c.Y(q[0]); break;
            case 4: c.Z(q[0]); break;
            case 5: c.S(q[0]); break;
            case 6: c.Sdag(q[0]); break;
            case 7: c.T(q[0]); break;
            case 8: c.Tdag(q[0]); break;
            case 9: c.SX(q[0]); break;
            case 10: c.SY(q[0]); break;
            case 11: c.SZ(q[0]); break;
            case 12: c.Rx(q[0], a); break;
            case 13: c.Ry(q[0], a); break;
            case 14: c.Rz(q[0], a); break;
            case 15: c.U3(q[0], a, b, d); break;
            case 16: c.CNOT(q[0], q[1]); break;
            case 17: c.CY(q[0], q[1]); break;
            case 18: c.CZ(q[0], q[1]); break;
            case 19: c.CH(q[0], q[1]); break;
            case 20: c.CRx(q[0], q[1], a); break;
            case 21: c.CRy(q[0], q[1], a); break;
            case 22: c.CRz(q[0], q[1], a); break;
            case 23: c.CU3(q[0], q[1], a, b, d); break;
            case 24: c.CP(q[0], q[1], a); break;
            case 25: c.SWAP(q[0], q[1]); break;
            case 26: c.Toffoli(q[0], q[1], q[2]); break;
            case 27: c.Fredkin(q[0], q[1], q[2]); break;
            case 28: c.MCZ([q[0], q[1]], q[2]); break;
            case 29: c.MCX([q[0], q[1], q[2]], q[3]); break;
            case 30: c.MCZ([q[0], q[1], q[2]], q[3]); break;
        }
    }

    /// <summary>Reads back the unconditional subset of QASM that the exporter writes.</summary>
    private static QuantumCircuit ReadQasm(string qasm, int qubits)
    {
        QuantumCircuit c = new(qubits);

        foreach (Match m in Regex.Matches(qasm, @"^(?!qreg)(\w+)(?:\((.*?)\))? (q\[.*\]);\r?$", RegexOptions.Multiline))
        {
            int[] q = Regex.Matches(m.Groups[3].Value, @"\d+").Cast<Match>().Select(d => int.Parse(d.Value)).ToArray();
            double[] a = m.Groups[2].Value.Split([','], StringSplitOptions.RemoveEmptyEntries).Select(Angle).ToArray();

            switch (m.Groups[1].Value)
            {
                case "id": break;
                case "h": c.H(q[0]); break;
                case "x": c.X(q[0]); break;
                case "y": c.Y(q[0]); break;
                case "z": c.Z(q[0]); break;
                case "s": c.S(q[0]); break;
                case "sdg": c.Sdag(q[0]); break;
                case "t": c.T(q[0]); break;
                case "tdg": c.Tdag(q[0]); break;
                case "sx": c.SX(q[0]); break;
                case "rx": c.Rx(q[0], a[0]); break;
                case "ry": c.Ry(q[0], a[0]); break;
                case "rz": c.Rz(q[0], a[0]); break;
                case "u1": c.U3(q[0], 0, 0, a[0]); break;
                case "u3": c.U3(q[0], a[0], a[1], a[2]); break;
                case "cx": c.CNOT(q[0], q[1]); break;
                case "cy": c.CY(q[0], q[1]); break;
                case "cz": c.CZ(q[0], q[1]); break;
                case "ch": c.CH(q[0], q[1]); break;
                case "crx": c.CRx(q[0], q[1], a[0]); break;
                case "cry": c.CRy(q[0], q[1], a[0]); break;
                case "crz": c.CRz(q[0], q[1], a[0]); break;
                case "cu1": c.CP(q[0], q[1], a[0]); break;
                case "cu3": c.CU3(q[0], q[1], a[0], a[1], a[2]); break;
                case "swap": c.SWAP(q[0], q[1]); break;
                case "ccx": c.Toffoli(q[0], q[1], q[2]); break;
                case "cswap": c.Fredkin(q[0], q[1], q[2]); break;
                default: throw new FormatException(m.Value);
            }
        }

        return c;

        static double Angle(string text)
        {
            Match pi = Regex.Match(text, @"^(-?)pi/(\d+)$");
            return pi.Success
                ? (pi.Groups[1].Value == "-" ? -1 : 1) * Math.PI / int.Parse(pi.Groups[2].Value)
                : double.Parse(text, CultureInfo.InvariantCulture);
        }
    }
}
