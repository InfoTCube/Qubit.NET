using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Qubit.NET.Gates;

namespace Qubit.NET.Import;

/// <summary>
/// Reads circuits written in OpenQASM 2.0, the interchange format used by Qiskit and IBM Quantum.
/// </summary>
public static class QasmImporter
{
    /// <summary>
    /// Builds a circuit from an OpenQASM 2.0 program.
    /// </summary>
    /// <param name="qasm">The QASM source text.</param>
    /// <returns>The circuit.</returns>
    /// <example>
    /// <code>
    /// QuantumCircuit qc = QasmImporter.FromQasm(File.ReadAllText("bell.qasm"));
    /// </code>
    /// </example>
    /// <remarks>
    /// <para>
    /// Registers are numbered in the order they are declared, so the first qubit of the first
    /// <c>qreg</c> is qubit 0, and likewise for classical bits.
    /// </para>
    /// <para>
    /// Measurements that directly follow each other become a single one, so that
    /// <see cref="Simulation.Simulator"/> counts their outcomes together. Its bitstring has the
    /// highest classical bit first, as in Qiskit.
    /// </para>
    /// <para>
    /// Gates defined in the program are replaced by their contents, and barriers are ignored.
    /// Gates may differ from the original by a global phase, which cannot be observed.
    /// </para>
    /// </remarks>
    /// <exception cref="FormatException">Thrown if the program is not valid. The message has the line number.</exception>
    /// <exception cref="NotSupportedException">
    /// Thrown if the program is valid but cannot be simulated here: it is not OpenQASM 2.0, uses an
    /// opaque gate, includes a file other than qelib1.inc, has too many qubits or classical bits,
    /// or is nested too deeply.
    /// </exception>
    public static QuantumCircuit FromQasm(string qasm)
    {
        if (qasm is null) throw new ArgumentNullException(nameof(qasm));

        try
        {
            return new Parser(Tokenize(Library, "qelib1.inc line"), Tokenize(qasm, "Line")).Run();
        }
        catch (InsufficientExecutionStackException e)
        {
            throw new NotSupportedException("The program's brackets or gate definitions are nested too deeply.", e);
        }
    }

    /// <summary>Far more than any real program uses, but few enough to always fit in memory.</summary>
    private const int MaxClassicalBits = 1 << 20;

    /// <summary>
    /// The gates of qelib1.inc that have no direct counterpart in <see cref="QuantumCircuit"/>.
    /// </summary>
    private const string Library = """
        gate sxdg a { sx a; x a; }
        gate csx c,t { h t; cu1(pi/2) c,t; h t; }
        gate cu(theta,phi,lambda,gamma) c,t { u1(gamma) c; cu3(theta,phi,lambda) c,t; }
        gate rzz(theta) a,b { cx a,b; rz(theta) b; cx a,b; }
        gate rxx(theta) a,b { h a; h b; rzz(theta) a,b; h a; h b; }
        gate ryy(theta) a,b { rx(pi/2) a; rx(pi/2) b; rzz(theta) a,b; rx(-pi/2) a; rx(-pi/2) b; }
        gate rccx a,b,c {
          h c; t c; cx b,c; tdg c; cx a,c; t c; cx b,c; tdg c; h c;
        }
        gate rc3x a,b,c,d {
          h d; t d; cx c,d; tdg d; h d;
          cx a,d; t d; cx b,d; tdg d; cx a,d; t d; cx b,d; tdg d;
          h d; t d; cx c,d; tdg d; h d;
        }
        gate c3sqrtx a,b,c,d {
          h d;
          cu1(pi/8) a,d;
          cx a,b; cu1(-pi/8) b,d; cx a,b; cu1(pi/8) b,d;
          cx b,c; cu1(-pi/8) c,d; cx a,c; cu1(pi/8) c,d;
          cx b,c; cu1(-pi/8) c,d; cx a,c; cu1(pi/8) c,d;
          h d;
        }
        """;

    /// <summary>The gates applied directly: how many angles and qubits each takes, and what it does.</summary>
    private static readonly Dictionary<string, (int Angles, int Qubits, Action<QuantumCircuit, double[], int[]> Apply)>
        BuiltIn = new()
        {
            ["U"] = (3, 1, (c, a, q) => c.U3(q[0], a[0], a[1], a[2])),
            ["u"] = (3, 1, (c, a, q) => c.U3(q[0], a[0], a[1], a[2])),
            ["u3"] = (3, 1, (c, a, q) => c.U3(q[0], a[0], a[1], a[2])),
            ["u2"] = (2, 1, (c, a, q) => c.U3(q[0], System.Math.PI / 2, a[0], a[1])),
            ["u1"] = (1, 1, (c, a, q) => c.U3(q[0], 0, 0, a[0])),
            ["p"] = (1, 1, (c, a, q) => c.U3(q[0], 0, 0, a[0])),
            ["u0"] = (1, 1, (c, _, q) => c.I(q[0])),
            ["id"] = (0, 1, (c, _, q) => c.I(q[0])),
            ["h"] = (0, 1, (c, _, q) => c.H(q[0])),
            ["x"] = (0, 1, (c, _, q) => c.X(q[0])),
            ["y"] = (0, 1, (c, _, q) => c.Y(q[0])),
            ["z"] = (0, 1, (c, _, q) => c.Z(q[0])),
            ["s"] = (0, 1, (c, _, q) => c.S(q[0])),
            ["sdg"] = (0, 1, (c, _, q) => c.Sdag(q[0])),
            ["t"] = (0, 1, (c, _, q) => c.T(q[0])),
            ["tdg"] = (0, 1, (c, _, q) => c.Tdag(q[0])),
            ["sx"] = (0, 1, (c, _, q) => c.SX(q[0])),
            ["rx"] = (1, 1, (c, a, q) => c.Rx(q[0], a[0])),
            ["ry"] = (1, 1, (c, a, q) => c.Ry(q[0], a[0])),
            ["rz"] = (1, 1, (c, a, q) => c.Rz(q[0], a[0])),
            ["CX"] = (0, 2, (c, _, q) => c.CNOT(q[0], q[1])),
            ["cx"] = (0, 2, (c, _, q) => c.CNOT(q[0], q[1])),
            ["cy"] = (0, 2, (c, _, q) => c.CY(q[0], q[1])),
            ["cz"] = (0, 2, (c, _, q) => c.CZ(q[0], q[1])),
            ["ch"] = (0, 2, (c, _, q) => c.CH(q[0], q[1])),
            ["crx"] = (1, 2, (c, a, q) => c.CRx(q[0], q[1], a[0])),
            ["cry"] = (1, 2, (c, a, q) => c.CRy(q[0], q[1], a[0])),
            ["crz"] = (1, 2, (c, a, q) => c.CRz(q[0], q[1], a[0])),
            ["cu1"] = (1, 2, (c, a, q) => c.CP(q[0], q[1], a[0])),
            ["cp"] = (1, 2, (c, a, q) => c.CP(q[0], q[1], a[0])),
            ["cu3"] = (3, 2, (c, a, q) => c.CU3(q[0], q[1], a[0], a[1], a[2])),
            ["swap"] = (0, 2, (c, _, q) => c.SWAP(q[0], q[1])),
            ["ccx"] = (0, 3, (c, _, q) => c.Toffoli(q[0], q[1], q[2])),
            ["cswap"] = (0, 3, (c, _, q) => c.Fredkin(q[0], q[1], q[2])),
            ["c3x"] = (0, 4, (c, _, q) => c.MCX([q[0], q[1], q[2]], q[3])),
            ["c4x"] = (0, 5, (c, _, q) => c.MCX([q[0], q[1], q[2], q[3]], q[4]))
        };

    private enum Kind { Name, Number, Text, Symbol, End }

    private sealed class Token(Kind kind, string text, string line)
    {
        public Kind Kind => kind;
        public string Text => text;

        /// <summary>Where it is, as error messages put it.</summary>
        public string Line => line;
    }

    private static readonly Regex TokenPattern = new(
        """\G(?:(?<space>\s+|//[^\n]*)|(?<name>[A-Za-z_][A-Za-z0-9_]*)|(?<number>(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?)|(?<text>"[^"\n]*")|(?<symbol>->|==|[][(){};,+*/^-]))""",
        RegexOptions.CultureInvariant);

    private static List<Token> Tokenize(string source, string lineLabel)
    {
        List<Token> tokens = new();
        int line = 1;

        // Files saved by some Windows editors start with a byte order mark.
        for (int at = source.StartsWith("\uFEFF", StringComparison.Ordinal) ? 1 : 0; at < source.Length;)
        {
            Match match = TokenPattern.Match(source, at);

            if (!match.Success) throw new FormatException($"{lineLabel} {line}: unexpected character '{source[at]}'.");

            Kind? kind = match.Groups["name"].Success ? Kind.Name
                : match.Groups["number"].Success ? Kind.Number
                : match.Groups["text"].Success ? Kind.Text
                : match.Groups["symbol"].Success ? Kind.Symbol
                : null;

            if (kind is { } found) tokens.Add(new Token(found, match.Value, $"{lineLabel} {line}"));

            line += match.Value.Count(c => c == '\n');
            at += match.Length;
        }

        tokens.Add(new Token(Kind.End, "end of file", $"{lineLabel} {line}"));

        return tokens;
    }

    /// <summary>A gate defined in the source. Its body is read again every time it is used.</summary>
    private sealed class Definition(string name, List<Token> tokens, int body, List<string> angles, List<string> qubits)
    {
        public string Name => name;

        /// <summary>The source it is in.</summary>
        public List<Token> Tokens => tokens;

        /// <summary>Index of the first token of the body, or -1 for an opaque gate.</summary>
        public int Body => body;

        public List<string> Angles => angles;
        public List<string> Qubits => qubits;
    }

    private sealed class Parser(List<Token> library, List<Token> program)
    {
        private List<Token> _tokens = library;
        private int _next;

        private QuantumCircuit _circuit = null!;   // created once the registers have been counted

        private readonly List<Definition> _definitions = new();
        private readonly Dictionary<string, (int Start, int Size)> _qubits = new();
        private readonly Dictionary<string, (int Start, int Size)> _bits = new();

        /// <summary>Measurements not yet added to the circuit, as more may follow.</summary>
        private readonly List<(int Qubit, int Bit)> _measurements = new();

        private static readonly Dictionary<string, double> NoAngles = new();

        public QuantumCircuit Run()
        {
            while (Peek.Kind != Kind.End) Statement();

            _tokens = program;
            _next = 0;

            if (!TryTake("OPENQASM")) throw Error("expected 'OPENQASM 2.0;'");
            if (Peek.Text is not ("2.0" or "2"))
                throw new NotSupportedException($"{Peek.Line}: only OpenQASM 2.0 is supported, not {Peek.Text}.");
            _next++;
            Take(";");

            CreateCircuit();

            while (Peek.Kind != Kind.End) Statement();

            FlushMeasurements();

            return _circuit;
        }

        private Token Peek => _tokens[_next];

        private FormatException Error(string message) => new($"{Peek.Line}: {message}.");

        private bool TryTake(string text)
        {
            if (Peek.Text != text || Peek.Kind == Kind.End) return false;

            _next++;
            return true;
        }

        private void Take(string text)
        {
            if (!TryTake(text)) throw Error($"expected '{text}' but found '{Peek.Text}'");
        }

        private string Name()
        {
            if (Peek.Kind != Kind.Name) throw Error($"expected a name but found '{Peek.Text}'");

            return _tokens[_next++].Text;
        }

        private int Integer()
        {
            if (Peek.Kind != Kind.Number
                || !int.TryParse(Peek.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
                throw Error($"expected a whole number but found '{Peek.Text}'");

            _next++;
            return value;
        }

        /// <summary>
        /// Registers can be declared anywhere, but the circuit's size is fixed, so this looks
        /// through the whole program for them.
        /// </summary>
        private void CreateCircuit()
        {
            int start = _next;
            long qubits = 0, bits = 0;

            for (; Peek.Kind != Kind.End; _next++)
            {
                if (Peek is not { Kind: Kind.Name, Text: "qreg" or "creg" }) continue;

                bool quantum = Name() == "qreg";
                Name();
                Take("[");
                if (quantum) qubits += Integer(); else bits += Integer();

                if (qubits > QuantumCircuit.MaxQubitCount)
                    throw new NotSupportedException(
                        $"{Peek.Line}: at most {QuantumCircuit.MaxQubitCount} qubits can be simulated.");
                if (bits > MaxClassicalBits)
                    throw new NotSupportedException($"{Peek.Line}: at most {MaxClassicalBits} classical bits are supported.");
            }

            if (qubits == 0) throw Error("the program has no qubits");

            _next = start;
            _circuit = new QuantumCircuit((int)qubits, (int)System.Math.Max(qubits, bits));
        }

        private void Statement()
        {
            if (TryTake("include"))
            {
                if (Peek.Kind != Kind.Text) throw Error("expected a file name in quotes");
                if (Peek.Text != "\"qelib1.inc\"")
                    throw new NotSupportedException($"{Peek.Line}: only qelib1.inc can be included, not {Peek.Text}.");

                _next++;
                Take(";");
            }
            else if (TryTake("qreg")) Register(_qubits);
            else if (TryTake("creg")) Register(_bits);
            else if (TryTake("gate")) Define(opaque: false);
            else if (TryTake("opaque")) Define(opaque: true);
            else if (TryTake("barrier"))
            {
                Arguments(_qubits);
                Take(";");
            }
            else if (TryTake("if")) Operation(Condition());
            else Operation([]);
        }

        private void Register(Dictionary<string, (int Start, int Size)> registers)
        {
            if (_qubits.ContainsKey(Peek.Text) || _bits.ContainsKey(Peek.Text))
                throw Error($"'{Peek.Text}' is already declared");

            string name = Name();
            Take("[");
            int size = Integer();
            if (size == 0) throw Error($"register '{name}' is empty");
            Take("]");
            Take(";");

            registers[name] = (registers.Values.Sum(r => r.Size), size);
        }

        private void Define(bool opaque)
        {
            string name = Name();
            List<string> angles = new();

            if (TryTake("(") && !TryTake(")"))
            {
                angles = Names();
                Take(")");
            }

            List<string> qubits = Names();

            if (angles.Distinct().Count() != angles.Count || qubits.Distinct().Count() != qubits.Count)
                throw Error($"gate '{name}' uses a parameter name twice");

            if (opaque) Take(";"); else Take("{");

            _definitions.Add(new Definition(name, _tokens, opaque ? -1 : _next, angles, qubits));

            if (opaque) return;

            while (!TryTake("}"))
            {
                if (Peek.Kind == Kind.End) throw Error($"gate '{name}' has no closing '}}'");
                _next++;
            }
        }

        private List<string> Names()
        {
            List<string> names = [Name()];

            while (TryTake(",")) names.Add(Name());

            return names;
        }

        /// <summary>Reads "(c == 3)" as the value every bit of the register must have.</summary>
        private (int Bit, int Value)[] Condition()
        {
            Take("(");
            var register = Find(_bits);
            Take("==");

            if (Peek.Kind != Kind.Number
                || !BigInteger.TryParse(Peek.Text, NumberStyles.None, CultureInfo.InvariantCulture, out BigInteger value))
                throw Error($"expected a whole number but found '{Peek.Text}'");

            if (!(value >> register.Size).IsZero)
                throw Error($"a register of {register.Size} bits can never be {value}");

            _next++;
            Take(")");

            return Enumerable.Range(0, register.Size)
                .Select(i => (register.Start + i, (value >> i).IsEven ? 0 : 1))
                .ToArray();
        }

        /// <summary>Reads a measurement, a reset or a gate, and adds it to the circuit.</summary>
        private void Operation((int Bit, int Value)[] conditions)
        {
            string line = Peek.Line;

            if (TryTake("measure"))
            {
                int[] qubits = Argument(_qubits);
                Take("->");
                int[] bits = Argument(_bits);
                Take(";");

                if (qubits.Length != bits.Length)
                    throw new FormatException($"{line}: cannot measure {qubits.Length} qubits into {bits.Length} bits.");

                Measure(qubits, bits, conditions);
                return;
            }

            FlushMeasurements();

            if (TryTake("reset"))
            {
                int[] qubits = Argument(_qubits);
                Take(";");

                When(conditions, () =>
                {
                    foreach (int qubit in qubits) _circuit.Reset(qubit);
                });
                return;
            }

            string name = Name();
            double[] angles = Angles(NoAngles);
            List<int[]> arguments = Arguments(_qubits);
            Take(";");

            // Registers are gone through side by side, while single qubits take part every time.
            int[] sizes = arguments.Select(a => a.Length).Where(length => length > 1).Distinct().ToArray();

            if (sizes.Length > 1) throw new FormatException($"{line}: the registers have different sizes.");

            When(conditions, () =>
            {
                for (int i = 0; i < sizes.DefaultIfEmpty(1).First(); i++)
                    Apply(line, name, angles, arguments.Select(a => a[a.Length == 1 ? 0 : i]).ToArray(), _definitions.Count);
            });
        }

        private void Measure(int[] qubits, int[] bits, (int Bit, int Value)[] conditions)
        {
            // A conditional measurement could change the condition of the next, so it stays alone.
            if (conditions.Length > 0 || _measurements.Any(m => qubits.Contains(m.Qubit) || bits.Contains(m.Bit)))
                FlushMeasurements();

            _measurements.AddRange(qubits.Zip(bits, (qubit, bit) => (qubit, bit)));

            if (conditions.Length > 0) When(conditions, FlushMeasurements);
        }

        private void FlushMeasurements()
        {
            if (_measurements.Count == 0) return;

            var ordered = _measurements.OrderByDescending(m => m.Bit).ToArray();
            _measurements.Clear();

            _circuit.Add(new Gate
            {
                GateType = GateType.Measure,
                TargetQubits = ordered.Select(m => m.Qubit).ToArray(),
                ClassicalBits = ordered.Select(m => m.Bit).ToArray()
            });
        }

        private void When((int Bit, int Value)[] conditions, Action body)
        {
            foreach (var (bit, value) in conditions)
            {
                Action inner = body;
                body = () => _circuit.When(bit, value, _ => inner());
            }

            body();
        }

        /// <summary>Applies a gate by name.</summary>
        /// <param name="line">Where it is used, for error messages.</param>
        /// <param name="name">The gate's name.</param>
        /// <param name="angles">Its angles.</param>
        /// <param name="qubits">The qubits it acts on.</param>
        /// <param name="known">
        /// How many of the definitions can be used. A gate only knows the ones before it, so it
        /// cannot contain itself.
        /// </param>
        private void Apply(string line, string name, double[] angles, int[] qubits, int known)
        {
            // The program's own definitions come first, as it may define the standard gates itself.
            int index = known == 0 ? -1 : _definitions.FindLastIndex(known - 1, d => d.Name == name);

            if (index >= 0)
            {
                Definition definition = _definitions[index];

                CheckCounts(line, name, angles, qubits, definition.Angles.Count, definition.Qubits.Count);

                if (definition.Body < 0)
                    throw new NotSupportedException($"{line}: gate '{name}' is opaque, so what it does is unknown.");

                Expand(definition, angles, qubits, index);
            }
            else if (BuiltIn.TryGetValue(name, out var gate))
            {
                CheckCounts(line, name, angles, qubits, gate.Angles, gate.Qubits);

                try
                {
                    gate.Apply(_circuit, angles, qubits);
                }
                catch (ArgumentException e)   // an infinite angle
                {
                    throw new FormatException($"{line}: {e.Message}", e);
                }
            }
            else
            {
                throw new FormatException($"{line}: unknown gate '{name}'.");
            }
        }

        private static void CheckCounts(string line, string name, double[] angles, int[] qubits,
            int expectedAngles, int expectedQubits)
        {
            if (angles.Length != expectedAngles)
                throw new FormatException($"{line}: gate '{name}' takes {expectedAngles} angles, not {angles.Length}.");
            if (qubits.Length != expectedQubits)
                throw new FormatException($"{line}: gate '{name}' takes {expectedQubits} qubits, not {qubits.Length}.");
            if (qubits.Distinct().Count() != qubits.Length)
                throw new FormatException($"{line}: gate '{name}' is given the same qubit twice.");
        }

        /// <summary>Runs through the body of a gate, then returns to where it was used.</summary>
        private void Expand(Definition definition, double[] angles, int[] qubits, int known)
        {
            // Definitions can be nested deeply enough to crash the process otherwise.
            RuntimeHelpers.EnsureSufficientExecutionStack();

            var (tokens, next) = (_tokens, _next);
            (_tokens, _next) = (definition.Tokens, definition.Body);

            Dictionary<string, double> angleValues = new();
            for (int i = 0; i < angles.Length; i++) angleValues[definition.Angles[i]] = angles[i];

            while (!TryTake("}"))
            {
                string line = Peek.Line;
                string name = Name();
                double[] innerAngles = name == "barrier" ? [] : Angles(angleValues);
                int[] innerQubits = Names().Select(q => definition.Qubits.IndexOf(q) is >= 0 and var i
                    ? qubits[i]
                    : throw new FormatException($"{line}: unknown qubit '{q}'.")).ToArray();
                Take(";");

                if (name != "barrier") Apply(line, name, innerAngles, innerQubits, known);
            }

            (_tokens, _next) = (tokens, next);
        }

        private (int Start, int Size) Find(Dictionary<string, (int Start, int Size)> registers)
        {
            if (Peek.Kind == Kind.Name && registers.TryGetValue(Peek.Text, out var register))
            {
                _next++;
                return register;
            }

            throw Error($"'{Peek.Text}' is not a {(registers == _qubits ? "quantum" : "classical")} register");
        }

        private List<int[]> Arguments(Dictionary<string, (int Start, int Size)> registers)
        {
            List<int[]> arguments = [Argument(registers)];

            while (TryTake(",")) arguments.Add(Argument(registers));

            return arguments;
        }

        /// <summary>Reads "q" as every index of the register, or "q[1]" as a single one.</summary>
        private int[] Argument(Dictionary<string, (int Start, int Size)> registers)
        {
            string name = Peek.Text;
            var register = Find(registers);

            if (!TryTake("[")) return Enumerable.Range(register.Start, register.Size).ToArray();

            int index = Integer();
            if (index >= register.Size) throw Error($"{name}[{index}] does not exist");
            Take("]");

            return [register.Start + index];
        }

        private double[] Angles(Dictionary<string, double> names)
        {
            List<double> angles = new();

            if (TryTake("(") && !TryTake(")"))
            {
                do angles.Add(Sum(names)); while (TryTake(","));
                Take(")");
            }

            return angles.ToArray();
        }

        private double Sum(Dictionary<string, double> names)
        {
            double value = Product(names);

            while (true)
            {
                if (TryTake("+")) value += Product(names);
                else if (TryTake("-")) value -= Product(names);
                else return value;
            }
        }

        private double Product(Dictionary<string, double> names)
        {
            double value = Signed(names);

            while (true)
            {
                if (TryTake("*")) value *= Signed(names);
                else if (TryTake("/")) value /= Signed(names);
                else return value;
            }
        }

        private double Signed(Dictionary<string, double> names)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();   // for thousands of nested brackets

            if (TryTake("-")) return -Signed(names);
            if (TryTake("+")) return Signed(names);

            double value = Value(names);

            return TryTake("^") ? System.Math.Pow(value, Signed(names)) : value;
        }

        private double Value(Dictionary<string, double> names)
        {
            if (TryTake("("))
            {
                double inner = Sum(names);
                Take(")");
                return inner;
            }

            Token token = Peek;

            if (token.Kind == Kind.Number)
            {
                _next++;
                return double.Parse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            string name = Name();

            if (names.TryGetValue(name, out double value)) return value;
            if (name == "pi") return System.Math.PI;

            Func<double, double> function = name switch
            {
                "sin" => System.Math.Sin,
                "cos" => System.Math.Cos,
                "tan" => System.Math.Tan,
                "exp" => System.Math.Exp,
                "ln" => System.Math.Log,
                "sqrt" => System.Math.Sqrt,
                _ => throw new FormatException($"{token.Line}: unknown name '{name}'.")
            };

            Take("(");
            double argument = Sum(names);
            Take(")");

            return function(argument);
        }
    }
}
