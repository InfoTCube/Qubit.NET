using System.Globalization;
using System.Text;
using Qubit.NET.Gates;
using Qubit.NET.Utilities;

namespace Qubit.NET.Export;

/// <summary>
/// Exports circuits to OpenQASM 2.0, the interchange format used by Qiskit and IBM Quantum.
/// </summary>
public static class QasmExporter
{
    /// <summary>
    /// Converts the circuit to an OpenQASM 2.0 program.
    /// </summary>
    /// <param name="circuit">The circuit to export.</param>
    /// <returns>The QASM source text.</returns>
    /// <example>
    /// <code>
    /// var qc = new QuantumCircuit(2);
    /// qc.H(0);
    /// qc.CNOT(0, 1);
    /// qc.Measure();
    ///
    /// File.WriteAllText("bell.qasm", qc.ToQasm());
    /// </code>
    /// The result can be loaded straight into Qiskit with
    /// <c>QuantumCircuit.from_qasm_file("bell.qasm")</c>.
    /// </example>
    /// <exception cref="NotSupportedException">
    /// Thrown if the circuit contains something OpenQASM 2.0 cannot express: a custom gate, noise, a
    /// gate conditioned on more than one classical bit, or a multi-controlled gate with more
    /// than <see cref="MaxExportedControls"/> controls.
    /// </exception>
    /// <remarks>
    /// Classical bits are one register, <c>c</c>, unless the circuit has conditional gates.
    /// OpenQASM 2.0 can only compare a whole register, so those circuits get a one-bit
    /// register per classical bit instead: <c>c0</c>, <c>c1</c> and so on.
    /// </remarks>
    public static string ToQasm(this QuantumCircuit circuit)
    {
        StringBuilder sb = new();

        sb.AppendLine("OPENQASM 2.0;");
        sb.AppendLine("include \"qelib1.inc\";");
        sb.AppendLine();
        sb.AppendLine($"qreg q[{circuit.QubitCount}];");

        bool splitBits = circuit.Gates.Any(g => g.Conditions.Length > 0);

        if (splitBits)
        {
            for (int bit = 0; bit < circuit.ClassicalBitCount; bit++)
                sb.AppendLine($"creg c{bit}[1];");
        }
        else
        {
            sb.AppendLine($"creg c[{circuit.ClassicalBitCount}];");
        }

        sb.AppendLine();

        // Initializations are state preparation, which QASM cannot express directly. The
        // basis states have simple gate equivalents, and u3 reaches any other state.
        foreach (var init in circuit.Initializations)
        {
            switch (init.BasicState)
            {
                case Utilities.State.Zero:
                    break;
                case Utilities.State.One:
                    sb.AppendLine($"x q[{init.QubitIndex}];");
                    break;
                case Utilities.State.Plus:
                    sb.AppendLine($"h q[{init.QubitIndex}];");
                    break;
                case Utilities.State.Minus:
                    sb.AppendLine($"x q[{init.QubitIndex}];");
                    sb.AppendLine($"h q[{init.QubitIndex}];");
                    break;
                default:
                    sb.AppendLine(Prepare(init));
                    break;
            }
        }

        foreach (var gate in circuit.Gates)
        {
            string condition = Condition(gate);

            // An "if" covers a single statement, so it is repeated on each one.
            foreach (string statement in Emit(gate, splitBits))
                sb.Append(condition).AppendLine(statement);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Most controls a multi-controlled gate can have and still be exported. The expansion
    /// doubles in size with every control.
    /// </summary>
    private const int MaxExportedControls = 10;

    /// <summary>
    /// Prepares an arbitrary single-qubit state from |0⟩, up to an unobservable global phase.
    /// </summary>
    private static string Prepare(InitialState init)
    {
        double theta = 2 * System.Math.Atan2(init.Beta.Magnitude, init.Alpha.Magnitude);
        double phi = init.Beta.Phase - init.Alpha.Phase;

        return $"u3({Format(theta)},{Format(phi)},0) q[{init.QubitIndex}];";
    }

    private static string Condition(Gate gate)
    {
        var conditions = gate.Conditions.Distinct().ToArray();

        return conditions.Length switch
        {
            0 => string.Empty,
            1 => $"if (c{conditions[0].Bit}=={conditions[0].Value}) ",
            _ => throw new NotSupportedException(
                "OPENQASM 2.0 cannot condition a gate on more than one classical bit, so nested "
                + "When bodies cannot be exported.")
        };
    }

    private static IEnumerable<string> Emit(Gate gate, bool splitBits) => gate.GateType switch
    {
        GateType.Measure => Measure(gate, splitBits),
        GateType.MCZ => MultiControlledZ(gate),
        // Z between two Hadamards is X.
        GateType.MCX =>
        [
            $"h q[{gate.TargetQubits[0]}];", ..MultiControlledZ(gate), $"h q[{gate.TargetQubits[0]}];"
        ],
        _ => [EmitOne(gate)]
    };

    /// <summary>
    /// Expands a multi-controlled Z into cx and u1, which need no spare qubits.
    /// </summary>
    /// <remarks>
    /// Uses the identity x1·x2·…·xn = 2^(1-n) · Σ ±parity(S) over every non-empty subset S of
    /// the qubits, positive for odd-sized subsets: each term is one phase on one parity.
    /// </remarks>
    private static IEnumerable<string> MultiControlledZ(Gate gate)
    {
        if (gate.ControlQubits.Length > MaxExportedControls)
            throw new NotSupportedException(
                $"Multi-controlled gates can be exported with at most {MaxExportedControls} controls.");

        int[] qubits = [..gate.ControlQubits, ..gate.TargetQubits];
        List<string> statements = new();

        for (int subset = 1; subset < 1 << qubits.Length; subset++)
        {
            int[] members = qubits.Where((_, i) => (subset >> i & 1) != 0).ToArray();
            int last = members[members.Length - 1];

            // Collect the subset's parity on its last qubit, rotate, then undo.
            string[] parity = members.Take(members.Length - 1).Select(q => $"cx q[{q}],q[{last}];").ToArray();
            string sign = members.Length % 2 == 1 ? "" : "-";

            statements.AddRange(parity);
            statements.Add($"u1({sign}pi/{1 << (qubits.Length - 1)}) q[{last}];");
            statements.AddRange(parity);
        }

        return statements;
    }

    private static string EmitOne(Gate gate)
    {
        int[] t = gate.TargetQubits;
        int[] c = gate.ControlQubits;

        return gate.GateType switch
        {
            GateType.I => $"id q[{t[0]}];",
            GateType.H => $"h q[{t[0]}];",
            GateType.X => $"x q[{t[0]}];",
            GateType.Y => $"y q[{t[0]}];",
            GateType.Z => $"z q[{t[0]}];",
            GateType.S => $"s q[{t[0]}];",
            GateType.Sdag => $"sdg q[{t[0]}];",
            GateType.T => $"t q[{t[0]}];",
            GateType.Tdag => $"tdg q[{t[0]}];",
            GateType.SX => $"sx q[{t[0]}];",
            // No qelib1 primitive for sqrt(Y) or sqrt(Z); sqrt(Y) is a u3 up to global phase.
            GateType.SY => $"u3(pi/2,0,0) q[{t[0]}];",
            GateType.SZ => $"s q[{t[0]}];",
            GateType.Rx => $"rx({Angles(gate)}) q[{t[0]}];",
            GateType.Ry => $"ry({Angles(gate)}) q[{t[0]}];",
            GateType.Rz => $"rz({Angles(gate)}) q[{t[0]}];",
            GateType.U3 => $"u3({Angles(gate)}) q[{t[0]}];",
            GateType.CNOT => $"cx q[{c[0]}],q[{t[0]}];",
            GateType.CY => $"cy q[{c[0]}],q[{t[0]}];",
            GateType.CZ => $"cz q[{c[0]}],q[{t[0]}];",
            GateType.CH => $"ch q[{c[0]}],q[{t[0]}];",
            GateType.CRx => $"crx({Angles(gate)}) q[{c[0]}],q[{t[0]}];",
            GateType.CRy => $"cry({Angles(gate)}) q[{c[0]}],q[{t[0]}];",
            GateType.CRz => $"crz({Angles(gate)}) q[{c[0]}],q[{t[0]}];",
            GateType.CU3 => $"cu3({Angles(gate)}) q[{c[0]}],q[{t[0]}];",
            GateType.CP => $"cu1({Angles(gate)}) q[{c[0]}],q[{t[0]}];",
            GateType.SWAP => $"swap q[{t[0]}],q[{t[1]}];",
            GateType.Toffoli => $"ccx q[{c[1]}],q[{c[0]}],q[{t[0]}];",
            GateType.Fredkin => $"cswap q[{c[0]}],q[{t[1]}],q[{t[0]}];",
            GateType.Reset => $"reset q[{t[0]}];",
            GateType.Custom => throw new NotSupportedException(
                "Custom gates have no OPENQASM 2.0 equivalent. Rebuild the operation from "
                + "standard gates before exporting."),
            _ when gate.Matrix is null => throw new NotSupportedException(
                "OPENQASM 2.0 cannot express noise. Leave it out of the circuit and pass a "
                + "NoiseModel to Simulator.Run instead."),
            _ => throw new NotSupportedException($"Gate {gate.GateType} cannot be exported to QASM.")
        };
    }

    private static IEnumerable<string> Measure(Gate gate, bool splitBits)
    {
        // Ordered by classical bit for readability, except that a measurement overwriting
        // the bit it is conditioned on goes last: earlier, it would change the condition
        // seen by the remaining statements.
        return gate.TargetQubits
            .Zip(gate.ClassicalBits, (qubit, bit) => (Qubit: qubit, Bit: bit))
            .OrderBy(m => gate.Conditions.Any(c => c.Bit == m.Bit))
            .ThenBy(m => m.Bit)
            .Select(m => $"measure q[{m.Qubit}] -> {(splitBits ? $"c{m.Bit}[0]" : $"c[{m.Bit}]")};");
    }

    /// <summary>
    /// The angles the gate was built from, comma separated. Recorded at construction, so no
    /// reconstruction from the matrix is needed.
    /// </summary>
    private static string Angles(Gate gate) =>
        string.Join(",", gate.Parameters.Select(Format));

    /// <summary>Written with as many digits as it takes to read back as the same number.</summary>
    private static string Format(double value)
    {
        string text = value.ToString("R", CultureInfo.InvariantCulture);

        // On .NET Framework "R" is sometimes a digit or two short.
        if (double.Parse(text, CultureInfo.InvariantCulture) != value)
            text = value.ToString("G17", CultureInfo.InvariantCulture);

        // OpenQASM 2.0 only allows an exponent after a decimal point.
        return text.Contains("E") && !text.Contains(".") ? text.Replace("E", ".0E") : text;
    }
}
