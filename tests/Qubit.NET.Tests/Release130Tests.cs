using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Qubit.NET;
using Qubit.NET.Circuits;
using Qubit.NET.Export;
using Qubit.NET.Gates;
using Qubit.NET.Import;
using Qubit.NET.Simulation;
using Qubit.NET.Utilities;
using Qubit.NET.Visualization;
using static QubitNet.Tests.Amplitudes;

namespace QubitNet.Tests;

/// <summary>
/// Bugs fixed and features added in 1.3.0.
/// </summary>
public class Release130Tests
{
    private static QuantumCircuit Import(string body) =>
        QasmImporter.FromQasm("OPENQASM 2.0;\ninclude \"qelib1.inc\";\n" + body);

    /// <summary>Asserts that two matrices are equal up to a global phase.</summary>
    private static void AssertSameGate(Complex[,] expected, Complex[,] actual)
    {
        Assert.Equal(expected.Length, actual.Length);

        // |trace(A† B)| reaches the dimension only if A and B are the same up to a phase.
        Complex trace = expected.Cast<Complex>().Zip(actual.Cast<Complex>(), (a, b) => Complex.Conjugate(a) * b)
            .Aggregate(Complex.Zero, (sum, c) => sum + c);

        Assert.Equal(expected.GetLength(0), trace.Magnitude, 9);
    }

    private static Complex[,] Unitary(int qubits, Action<QuantumCircuit> build)
    {
        QuantumCircuit qc = new(qubits);
        build(qc);
        return qc.ToUnitary();
    }

    // ---- QASM import

    [Fact]
    public void Every_exportable_gate_survives_a_round_trip()
    {
        QuantumCircuit qc = new(5);
        for (int q = 0; q < 5; q++) qc.Ry(q, 0.3 + q);
        qc.I(0); qc.H(0); qc.X(1); qc.Y(2); qc.Z(3); qc.S(0); qc.Sdag(1); qc.T(2); qc.Tdag(3);
        qc.SX(0); qc.SY(1); qc.SZ(2); qc.Rx(0, 0.1); qc.Ry(1, -1e-7); qc.Rz(2, Math.PI / 3); qc.U3(3, 0.1, 0.2, 0.3);
        qc.CNOT(0, 1); qc.CY(1, 2); qc.CZ(2, 3); qc.CH(3, 4);
        qc.CRx(0, 1, 0.1); qc.CRy(1, 2, 0.2); qc.CRz(2, 3, 0.3); qc.CU3(3, 4, 0.1, 0.2, 0.3); qc.CP(4, 0, 0.5);
        qc.SWAP(0, 4); qc.Toffoli(0, 1, 2); qc.Fredkin(3, 1, 0); qc.MCX([0, 1, 2], 3); qc.MCZ([4, 3, 1], 0);

        AssertSameGate(qc.ToUnitary(), QasmImporter.FromQasm(qc.ToQasm()).ToUnitary());
    }

    [Fact]
    public void Random_circuits_survive_a_round_trip()
    {
        Random random = new(5);

        for (int run = 0; run < 30; run++)
        {
            QuantumCircuit qc = new(3);

            for (int i = 0; i < 25; i++)
            {
                int a = random.Next(3), b = (a + 1 + random.Next(2)) % 3;
                double angle = random.NextDouble() * 10 - 5;

                switch (random.Next(6))
                {
                    case 0: qc.H(a); break;
                    case 1: qc.U3(a, angle, angle / 3, -angle); break;
                    case 2: qc.CNOT(a, b); break;
                    case 3: qc.CU3(a, b, angle, 1, angle / 7); break;
                    case 4: qc.SX(a); break;
                    case 5: qc.Fredkin(a, b, 3 - a - b); break;
                }
            }

            AssertSameGate(qc.ToUnitary(), QasmImporter.FromQasm(qc.ToQasm()).ToUnitary());
        }
    }

    [Fact]
    public void Library_gates_do_what_their_names_say()
    {
        Complex i = Complex.ImaginaryOne;
        (string Qasm, int Qubits, Action<QuantumCircuit> Expected)[] cases =
        [
            ("u2(0.4,0.7) q[0];", 1, c => c.U3(0, Math.PI / 2, 0.4, 0.7)),
            ("p(0.4) q[0];", 1, c => c.Rz(0, 0.4)),
            ("sx q[0]; sxdg q[0];", 1, c => c.I(0)),
            ("csx q[0],q[1]; csx q[0],q[1];", 2, c => c.CNOT(0, 1)),
            // Only one csx, which tells it from its inverse.
            ("csx q[0],q[1];", 2, c => c.Custom(new Complex[,]
            {
                { 1, 0, 0, 0 }, { 0, 1, 0, 0 },
                { 0, 0, (1 + i) / 2, (1 - i) / 2 }, { 0, 0, (1 - i) / 2, (1 + i) / 2 }
            }, 0, 1)),
            ("cu(0.1,0.2,0.3,0.4) q[0],q[1];", 2, c => { c.CU3(0, 1, 0.1, 0.2, 0.3); c.Rz(0, 0.4); }),
            ("rzz(0.6) q[0],q[1];", 2, c => c.Custom(PauliRotation(QuantumGates.Z, 0.6), 0, 1)),
            ("rxx(0.6) q[0],q[1];", 2, c => c.Custom(PauliRotation(QuantumGates.X, 0.6), 0, 1)),
            ("ryy(0.6) q[0],q[1];", 2, c => c.Custom(PauliRotation(QuantumGates.Y, 0.6), 0, 1)),
            ("c3x q[0],q[1],q[2],q[3];", 4, c => c.MCX([0, 1, 2], 3)),
            ("c3sqrtx q[0],q[1],q[2],q[3]; c3sqrtx q[0],q[1],q[2],q[3];", 4, c => c.MCX([0, 1, 2], 3)),
            ("c4x q[0],q[1],q[2],q[3],q[4];", 5, c => c.MCX([0, 1, 2, 3], 4))
        ];

        foreach (var (qasm, qubits, expected) in cases)
            AssertSameGate(Unitary(qubits, expected), Import($"qreg q[{qubits}]; {qasm}").ToUnitary());
    }

    /// <summary>exp(-i angle/2 P⊗P)</summary>
    private static Complex[,] PauliRotation(Complex[,] pauli, double angle)
    {
        Complex[,] result = new Complex[4, 4];

        for (int r = 0; r < 4; r++)
        for (int c = 0; c < 4; c++)
            result[r, c] = (r == c ? Math.Cos(angle / 2) : 0)
                           - Complex.ImaginaryOne * Math.Sin(angle / 2) * pauli[r >> 1, c >> 1] * pauli[r & 1, c & 1];

        return result;
    }

    [Theory]
    [InlineData("rccx q[0],q[1],q[2];", 3)]
    [InlineData("rc3x q[0],q[1],q[2],q[3];", 4)]
    public void Relative_phase_toffolis_flip_the_same_states_as_toffoli(string gate, int qubits)
    {
        Complex[,] actual = Import($"qreg q[{qubits}]; {gate}").ToUnitary();
        Complex[,] expected = Unitary(qubits, c => c.MCX(Enumerable.Range(0, qubits - 1).ToArray(), qubits - 1));

        for (int r = 0; r < actual.GetLength(0); r++)
        for (int c = 0; c < actual.GetLength(0); c++)
            Assert.Equal(expected[r, c].Magnitude, actual[r, c].Magnitude, 9);
    }

    [Theory]
    [InlineData("pi/2", Math.PI / 2)]
    [InlineData("-3*pi/4", -3 * Math.PI / 4)]
    [InlineData("1 - 2 - 3", -4)]
    [InlineData("8/4/2", 1)]
    [InlineData("-2^2", -4)]
    [InlineData("2^3^0", 2)]
    [InlineData("2^-1", 0.5)]
    [InlineData("(1+2)*.5e1", 15)]
    [InlineData("sin(0.5)+cos(0.5)*tan(0.5)", 0.958851077208406)]
    [InlineData("ln(exp(sqrt(2.)))", 1.4142135623730951)]
    public void Angle_expressions_are_evaluated(string expression, double expected)
    {
        Assert.Equal(expected, RxAngle(Import($"qreg q[1]; rx({expression}) q[0];").ToQasm()), 12);
    }

    /// <summary>The angle of the only rx gate in a program.</summary>
    private static double RxAngle(string qasm) =>
        double.Parse(Regex.Match(qasm, @"rx\((.*)\)").Groups[1].Value, CultureInfo.InvariantCulture);

    [Fact]
    public void Registers_are_numbered_in_order_and_gates_spread_over_them()
    {
        QuantumCircuit qc = Import("""
            qreg a[2]; // two qubits
            x a;
            qreg b[2];
            cx a,b;
            barrier a,b[0];
            cx a[0],b;
            """);

        Assert.Equal(4, qc.QubitCount);
        Assert.Equal("0011", qc.GetProbabilities().Single().Key);
    }

    [Fact]
    public void Defined_gates_are_expanded()
    {
        QuantumCircuit qc = Import("""
            gate turn(a, b) x, y { ry(a/2) x; barrier x,y; cx x,y; rz(-b) y; }
            gate twice(a) p,q { turn(a,2*a) q,p; turn(a,a) p,q; }
            gate nothing() q { }
            qreg q[2];
            twice(0.3) q[0],q[1];
            nothing q[0];
            """);

        AssertSameGate(Unitary(2, c =>
        {
            c.Ry(1, 0.15); c.CNOT(1, 0); c.Rz(0, -0.6);
            c.Ry(0, 0.15); c.CNOT(0, 1); c.Rz(1, -0.3);
        }), qc.ToUnitary());
    }

    [Fact]
    public void Programs_can_redefine_standard_gates()
    {
        // rxx comes from the library and keeps using the library's rzz.
        QuantumCircuit qc = Import("""
            gate rzz(a) x,y { x x; }
            gate own a,b { rzz(1) a,b; }
            qreg q[2];
            own q[0],q[1];
            rxx(0.6) q[0],q[1];
            """);

        AssertSameGate(Unitary(2, c => { c.X(0); c.Custom(PauliRotation(QuantumGates.X, 0.6), 0, 1); }), qc.ToUnitary());

        // A gate cannot contain itself: this h is the standard one.
        AssertSameGate(QuantumGates.H, Import("gate h a { h a; } qreg q[1]; h q[0];").ToUnitary());
    }

    [Fact]
    public void Consecutive_measurements_are_counted_together()
    {
        QuantumCircuit bell = BellStates.PhiPlus();
        bell.Measure();
        QuantumCircuit qc = QasmImporter.FromQasm(bell.ToQasm());

        MeasurementResult result = Assert.Single(Simulator.Run(qc, 200));
        Assert.Equal(["00", "11"], result.Counts.Keys.OrderBy(k => k, StringComparer.Ordinal));

        // The highest classical bit comes first, whatever the order of the statements.
        qc = Import("qreg q[2]; creg c[2]; x q[0]; measure q[0] -> c[1]; barrier q; measure q[1] -> c[0];");
        Assert.Equal("10", Simulator.Run(qc).Single().MostFrequent);

        // Not the same measurement: the second reuses the qubit.
        qc = Import("qreg q[1]; creg c[2]; x q[0]; measure q[0] -> c[0]; measure q[0] -> c[1];");
        Assert.Equal(2, Simulator.Run(qc).Count);
        Assert.Equal(1, qc.ClassicalBit(1));
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(5, 1)]
    public void Conditions_compare_the_whole_register(int value, int expected)
    {
        QuantumCircuit qc = Import($"""
            qreg q[3]; qreg r[1]; creg other[1]; creg c[3];
            x q[0]; x q[2];
            measure q -> c;
            if (c == {value}) x r[0];
            """);

        Assert.Equal(expected, qc.QubitProbability(3), 9);
        Assert.Equal(expected, Simulator.Expectation(qc, "ZIII", 1) < 0 ? 1 : 0);
    }

    [Fact]
    public void A_conditional_measurement_reads_its_condition_once()
    {
        // The first bit read changes c, which must not stop the second.
        QuantumCircuit qc = Import("qreg q[2]; creg c[2]; x q; if (c==0) measure q -> c; if (c==3) reset q;");

        Assert.Equal((1, 1), (qc.ClassicalBit(0), qc.ClassicalBit(1)));
        Assert.Equal("00", qc.GetProbabilities().Single().Key);
    }

    [Fact]
    public void Teleportation_survives_a_round_trip()
    {
        QuantumCircuit qc = QasmImporter.FromQasm(Algorithms.Teleportation(c => c.Ry(0, 0.9)).ToQasm());

        Assert.Equal(Math.Cos(0.9), Simulator.Expectation(qc, "ZII", 50), 9);
        Assert.Equal(Math.Sin(0.9), Simulator.Expectation(qc, "XII", 50), 9);
    }

    [Theory]
    [InlineData("qreg q[1];\nfoo q[0];", 4, "unknown gate 'foo'")]
    [InlineData("qreg q[1];\nh q[1];", 4, "does not exist")]
    [InlineData("qreg q[1];\nh q[0]", 4, "expected ';'")]
    [InlineData("qreg q[1];\nh r[0];", 4, "not a quantum register")]
    [InlineData("qreg q[2];\ncx q[0],q[0];", 4, "same qubit twice")]
    [InlineData("qreg q[2];\ncx q[0];", 4, "takes 2 qubits")]
    [InlineData("qreg q[1];\nrx q[0];", 4, "takes 1 angles")]
    [InlineData("qreg q[1];\nrx(1/0) q[0];", 4, "finite")]
    [InlineData("qreg q[1];\nrx(two) q[0];", 4, "unknown name 'two'")]
    [InlineData("qreg q[1];\nh q[0]; $", 4, "unexpected character '$'")]
    [InlineData("qreg q[2]; qreg r[3];\ncx q,r;", 4, "different sizes")]
    [InlineData("qreg q[2]; creg c[1];\nmeasure q -> c;", 4, "cannot measure")]
    [InlineData("qreg q[1]; creg c[1];\nif (c==2) x q[0];", 4, "can never be 2")]
    [InlineData("qreg q[1];\ncreg q[1];", 4, "already declared")]
    [InlineData("qreg q[1];\ngate g a { h b; }\ng q[0];", 4, "unknown qubit 'b'")]
    [InlineData("qreg q[1];\ngate g a { g a; }\ng q[0];", 4, "unknown gate 'g'")]
    [InlineData("qreg q[1];\ngate g a { h a;", 4, "no closing")]
    [InlineData("creg c[1];", 3, "no qubits")]
    public void Mistakes_are_reported_with_their_line(string body, int line, string message)
    {
        FormatException e = Assert.Throws<FormatException>(() => Import(body));

        Assert.StartsWith($"Line {line}: ", e.Message);
        Assert.Contains(message, e.Message);
    }

    [Theory]
    [InlineData("OPENQASM 3.0;\nqubit q;")]
    [InlineData("OPENQASM 2.0;\ninclude \"other.inc\";\nqreg q[1];")]
    [InlineData("OPENQASM 2.0;\nqreg q[27];")]
    [InlineData("OPENQASM 2.0;\nqreg q[1]; creg c[2147483647];")]
    [InlineData("OPENQASM 2.0;\nopaque magic q;\nqreg q[1];\nmagic q[0];")]
    public void Unsupported_programs_are_refused(string qasm)
    {
        Assert.Throws<NotSupportedException>(() => QasmImporter.FromQasm(qasm));
    }

    [Fact]
    public void Absurd_nesting_throws_instead_of_crashing()
    {
        string brackets = new('(', 200000);

        Assert.Throws<NotSupportedException>(() => Import($"qreg q[1]; rx({brackets}"));
    }

    // ---- classical bits

    [Fact]
    public void Circuits_can_have_more_classical_bits_than_qubits()
    {
        QuantumCircuit qc = new(1, 3);

        qc.X(0);
        qc.MeasureInto(0, 2);
        qc.When(2, 1, c => c.X(0));
        qc.MeasureInto(0, 1);

        Assert.Equal((0, 0, 1), (qc.ClassicalBit(0), qc.ClassicalBit(1), qc.ClassicalBit(2)));
        Assert.Equal(["1", "0"], Simulator.Run(qc, 10).Select(r => r.MostFrequent));
        Assert.Equal(0, new QuantumCircuit(qc).ClassicalBit(1));
        Assert.Equal(3, new QuantumCircuit(qc).ClassicalBitCount);
        Assert.Equal(1, Simulator.Expectation(qc, "Z", 5), 9);

        QuantumCircuit imported = QasmImporter.FromQasm(qc.ToQasm());
        Assert.Equal(3, imported.ClassicalBitCount);
        Assert.Equal(1, imported.ClassicalBit(2));

        QuantumCircuit larger = new(1, 4);
        larger.Append(qc);
        Assert.Equal(1, larger.ClassicalBit(2));

        Assert.Equal(3, new QuantumCircuit(1, 3).Inverse().ClassicalBitCount);
        Assert.Throws<ArgumentException>(() => new QuantumCircuit(1).Append(qc));
        Assert.Throws<ArgumentOutOfRangeException>(() => new QuantumCircuit(2, 1));
        Assert.Throws<QubitIndexOutOfRangeException>(() => qc.ClassicalBit(3));
    }

    [Fact]
    public void A_condition_on_an_unwritten_extra_bit_can_be_drawn()
    {
        QuantumCircuit qc = new(2, 5);
        qc.When(4, 0, c => c.H(1));

        Assert.Contains("[H]", qc.ToDiagram());
    }

    // ---- phase estimation

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(15)]
    public void Phase_estimation_finds_an_exact_phase(int answer)
    {
        QuantumCircuit qc = Algorithms.PhaseEstimation(4, 1, c => c.X(4),
            (c, control) => c.CP(control, 4, 2 * Math.PI * answer / 16));

        Assert.Equal(Convert.ToString(answer, 2).PadLeft(4, '0'), qc.Measure(3, 2, 1, 0));
    }

    [Fact]
    public void Phase_estimation_favours_the_closest_answer()
    {
        QuantumCircuit qc = Algorithms.PhaseEstimation(5, 1, c => c.X(5),
            (c, control) => c.CP(control, 5, 2 * Math.PI * 0.3));

        var best = qc.GetProbabilities().OrderByDescending(p => p.Value).First();

        Assert.Equal(10, Convert.ToInt32(best.Key.Substring(1), 2)); // 0.3 * 32 = 9.6
        Assert.True(best.Value > 0.4);
        Assert.Throws<ArgumentOutOfRangeException>(() => Algorithms.PhaseEstimation(0, 1, _ => { }, (_, _) => { }));
    }

    // ---- unitary

    [Fact]
    public void To_unitary_returns_the_gate_matrix()
    {
        AssertMatrixEqual(QuantumGates.CNOT, Unitary(2, c => c.CNOT(1, 0)));
        AssertMatrixEqual(Multiply(QuantumGates.T, QuantumGates.H), Unitary(1, c => { c.H(0); c.T(0); }));

        // Fed back through Custom, highest qubit first.
        Complex[,] qft = Unitary(3, c => c.QFT());
        AssertMatrixEqual(qft, Unitary(3, c => c.Custom(qft, 2, 1, 0)));
    }

    [Fact]
    public void To_unitary_refuses_circuits_without_one()
    {
        Action<QuantumCircuit>[] cases =
        [
            c => c.Measure(), c => c.Reset(0), c => c.BitFlip(0, 0.1),
            c => c.Initialize(0, State.One), c => c.When(0, 0, w => w.X(0))
        ];

        foreach (var build in cases)
            Assert.Throws<InvalidOperationException>(() => Unitary(1, build));

        Assert.Throws<InvalidOperationException>(() => new QuantumCircuit(13).ToUnitary());
    }

    // ---- fixes

    [Theory]
    [InlineData(Math.PI / 3)]
    [InlineData(1e-30)]
    [InlineData(-1.2345678901234567e-5)]
    [InlineData(1e20)]
    [InlineData(0.6822871999174)] // .NET Framework gets this one wrong by itself
    public void Angles_are_exported_with_every_digit(double angle)
    {
        QuantumCircuit qc = new(1);
        qc.Rx(0, angle);
        string qasm = qc.ToQasm();

        Assert.Equal(angle, RxAngle(qasm));
        Assert.Equal(qasm, QasmImporter.FromQasm(qasm).ToQasm());
        Assert.DoesNotMatch(@"\(-?\d+E", qasm); // an exponent needs a decimal point before it
    }

    [Fact]
    public void A_wrong_state_description_does_not_change_the_export()
    {
        QuantumCircuit qc = new(1);
        qc.Initialize(0, Complex.Zero, Complex.One, State.Zero);

        Assert.Equal(1, QasmImporter.FromQasm(qc.ToQasm()).QubitProbability(0), 9);
        Assert.Contains("(P)", qc.ToDiagram());

        qc = new(1);
        qc.Initialize(0, Complex.Zero, Complex.One, State.One);
        Assert.Contains("(1)", qc.ToDiagram());
    }

    [Fact]
    public void Null_qubit_lists_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new QuantumCircuit(1).QFT(null!));
        Assert.Throws<ArgumentNullException>(() => new QuantumCircuit(1).EntanglementEntropy(null!));
        Assert.Throws<ArgumentNullException>(() => QasmImporter.FromQasm(null!));
    }

    [Fact]
    public void Large_circuits_match_small_ones()
    {
        // 16 qubits take the parallel route and 3 do not. The extra qubits stay in |0>.
        QuantumCircuit small = new(3), large = new(16);

        foreach (QuantumCircuit qc in new[] { small, large })
        {
            qc.H(0); qc.Ry(1, 0.4); qc.CNOT(0, 2); qc.CRx(2, 1, 0.9); qc.Toffoli(0, 1, 2); qc.T(2); qc.H(2);
        }

        for (int i = 0; i < 8; i++)
            Assert.True(Complex.Abs(small.StateVector[i] - large.StateVector[i]) < Tolerance);

        // The same on the highest qubits, where the two halves of a pair are in different chunks.
        QuantumCircuit high = new(16);
        high.H(13); high.Ry(14, 0.4); high.CNOT(13, 15); high.CRx(15, 14, 0.9); high.Toffoli(13, 14, 15); high.T(15); high.H(15);

        for (int i = 0; i < 8; i++)
            Assert.True(Complex.Abs(small.StateVector[i] - high.StateVector[i << 13]) < Tolerance);
    }
}
