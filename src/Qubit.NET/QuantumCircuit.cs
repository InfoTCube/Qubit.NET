using System.Numerics;
using System.Text;
using Qubit.NET.Gates;
using Qubit.NET.Math;
using Qubit.NET.Simulation;
using Qubit.NET.Utilities;

namespace Qubit.NET;

/// <summary>
/// Represents a quantum register containing a given number of qubits.
/// Holds the state vector and provides methods to apply quantum gates and measure probabilities.
/// </summary>
public class QuantumCircuit
{
    /// <summary>
    /// Number of qubits in the register.
    /// </summary>
    public int QubitCount { get; }

    /// <summary>
    /// Number of classical bits, one per qubit unless the constructor was told otherwise.
    /// </summary>
    public int ClassicalBitCount => _classicalBits.Length;
    
    /// <summary>
    /// State vector representing the current quantum state.
    /// </summary>
    /// <remarks>
    /// Single-qubit gates are applied in place, so a reference kept across a gate call may
    /// observe the updated amplitudes rather than a snapshot. Clone it if you need one.
    /// </remarks>
    public Complex[] StateVector { get; private set; }

    /// <summary>
    /// Source of randomness used by the simulator.
    /// Defaults to a pseudo-random number generator but can be replaced
    /// with truly random numbers from API or even custom implementation.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when set to null.</exception>
    public IRandomSource RandomSource
    {
        get => _randomSource;
        set => _randomSource = value ?? throw new ArgumentNullException(nameof(value));
    }

    private IRandomSource _randomSource = new PseudoRandomSource();

    /// <summary>
    /// A list of quantum gates applied in the circuit.
    /// </summary>
    internal IList<Gate> Gates = new List<Gate>();
    
    /// <summary>
    /// A list of qubit initializations, each represented as a InitialState class.
    /// </summary>
    internal IList<InitialState> Initializations = new List<InitialState>();
    
    /// <summary>
    /// Tracks whether each qubit has been modified (i.e., had a gate recorded or been measured).
    /// This is used to prevent initialization of qubits after they have been altered,
    /// maintaining consistency with quantum circuit behavior.
    /// </summary>
    private readonly bool[] _isQubitModified;

    /// <summary>
    /// Classical bits holding measurement outcomes, at least one per qubit: measuring qubit q writes
    /// into classical bit q unless <see cref="MeasureInto"/> says otherwise.
    /// </summary>
    private readonly int[] _classicalBits;

    /// <summary>
    /// The conditions currently in force, one per enclosing <see cref="When"/> body.
    /// </summary>
    private (int Bit, int Value)[] _activeConditions = [];

    /// <summary>
    /// Largest supported qubit count. The state vector holds 2^n <see cref="Complex"/>
    /// values at 16 bytes each, and the CLR caps a single array at 2 GB, so 2^26 elements
    /// (1 GB) is the hard ceiling. Circuits near this limit need
    /// <c>gcAllowVeryLargeObjects</c> and several GB of free RAM.
    /// </summary>
    public const int MaxQubitCount = 26;

    /// <summary>
    /// Initializes quantum circuit with specified number of qubits in 0 state.
    /// </summary>
    /// <param name="qubitCount">Number of qubits, from 1 to <see cref="MaxQubitCount"/>.</param>
    public QuantumCircuit(int qubitCount) : this(qubitCount, qubitCount) { }

    /// <summary>
    /// Initializes quantum circuit with specified number of qubits in 0 state, and more classical
    /// bits than qubits, for circuits that measure the same qubit repeatedly.
    /// </summary>
    /// <param name="qubitCount">Number of qubits, from 1 to <see cref="MaxQubitCount"/>.</param>
    /// <param name="classicalBitCount">
    /// Number of classical bits. At least <paramref name="qubitCount"/>, because
    /// <see cref="Measure"/> writes qubit q into bit q. Use <see cref="MeasureInto"/> to reach the others.
    /// </param>
    public QuantumCircuit(int qubitCount, int classicalBitCount)
    {
        if (qubitCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(qubitCount), qubitCount, "Qubit count must be positive.");
        if (qubitCount > MaxQubitCount)
            throw new ArgumentOutOfRangeException(nameof(qubitCount), qubitCount,
                $"Qubit count can be at most {MaxQubitCount}.");
        if (classicalBitCount < qubitCount)
            throw new ArgumentOutOfRangeException(nameof(classicalBitCount), classicalBitCount,
                "There must be at least one classical bit per qubit.");

        QubitCount = qubitCount;
        StateVector = new Complex[1 << qubitCount];
        StateVector[0] = new Complex(1, 0);
        _isQubitModified = new bool[qubitCount];
        _classicalBits = new int[classicalBitCount];
    }

    /// <summary>
    /// Creates a new instance of the <see cref="QuantumCircuit"/> class by copying the properties of the provided <paramref name="qc"/> object.
    /// Initializes the new quantum circuit with the same number of qubits and state vector as the original.
    /// The state vector, gate list and initialization list are copied, so applying gates to
    /// either circuit afterwards leaves the other untouched. The recorded <see cref="Gate"/>
    /// entries themselves are shared, which is safe because they are never mutated after being appended.
    /// </summary>
    /// <param name="qc">The <see cref="QuantumCircuit"/> object to copy.</param>
    public QuantumCircuit(QuantumCircuit qc)
    {
        if (qc is null) throw new ArgumentNullException(nameof(qc));

        QubitCount = qc.QubitCount;
        StateVector = (Complex[])qc.StateVector.Clone();
        Gates = new List<Gate>(qc.Gates);
        Initializations = new List<InitialState>(qc.Initializations);
        _isQubitModified = (bool[])qc._isQubitModified.Clone();
        _classicalBits = (int[])qc._classicalBits.Clone();
        _randomSource = qc.RandomSource;
    }

    /// <summary>
    /// Measures the quantum register, collapsing the state to one of the basis states.
    /// The measurement is a probabilistic process where the state collapses to a classical bit (0 or 1) with respective probabilities.
    /// The method updates the quantum state vector after the measurement, reducing the state to the measured result.
    /// </summary>
    /// <param name="qubits">
    /// The qubits to measure, in the order their bits should appear in the result. Measures
    /// the whole register, highest qubit first, if omitted.
    /// </param>
    /// <returns>
    /// The outcome as a bitstring. Inside a <see cref="When"/> body whose condition does not
    /// hold nothing is measured, and the classical bits are returned as they stand.
    /// </returns>
    public string Measure(params int[] qubits)
    {
        if (qubits is null) throw new ArgumentNullException(nameof(qubits));

        int[] measured = qubits.Length == 0
            ? Enumerable.Range(0, QubitCount).Reverse().ToArray()
            : (int[])qubits.Clone();

        // Each measured qubit writes into the classical bit of the same index, so that
        // When() can condition on it without any extra bookkeeping.
        Add(new Gate
        {
            GateType = GateType.Measure,
            TargetQubits = measured,
            ClassicalBits = measured
        });

        return string.Concat(measured.Select(q => _classicalBits[q]));
    }

    /// <summary>
    /// Measures a single qubit and stores the outcome in the given classical bit, so that
    /// later gates can be conditioned on it with <see cref="When"/>.
    /// </summary>
    /// <param name="qubit">The index of the qubit to measure.</param>
    /// <param name="classicalBit">The classical bit to store the outcome in.</param>
    /// <returns>
    /// The measured value, 0 or 1. Inside a <see cref="When"/> body whose condition does not
    /// hold nothing is measured, and the classical bit is returned as it stands.
    /// </returns>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if either index is out of range.
    /// </exception>
    public int MeasureInto(int qubit, int classicalBit)
    {
        CheckClassicalBit(classicalBit);

        Add(new Gate
        {
            GateType = GateType.Measure,
            TargetQubits = [qubit],
            ClassicalBits = [classicalBit]
        });

        return _classicalBits[classicalBit];
    }

    /// <summary>
    /// Runs <paramref name="body"/> with every gate it applies conditioned on a classical
    /// bit, giving classical feedforward: the gates run only when the measured bit matches.
    /// </summary>
    /// <param name="classicalBit">The classical bit to test, written by a previous measurement.</param>
    /// <param name="value">The value the bit must hold, 0 or 1.</param>
    /// <param name="body">The gates to apply conditionally.</param>
    /// <example>
    /// Quantum teleportation's correction step:
    /// <code>
    /// qc.MeasureInto(0, 0);
    /// qc.MeasureInto(1, 1);
    /// qc.When(1, 1, c => c.X(2));
    /// qc.When(0, 1, c => c.Z(2));
    /// </code>
    /// </example>
    /// <remarks>
    /// Gates inside the body are always recorded, so <see cref="Simulation.Simulator"/>
    /// re-evaluates the condition on every shot. They are applied to this circuit's live
    /// state vector only when the condition currently holds. Bodies can be nested, in which
    /// case every enclosing condition must hold.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the value is not 0 or 1.</exception>
    public void When(int classicalBit, int value, Action<QuantumCircuit> body)
    {
        CheckClassicalBit(classicalBit);

        if (value is not (0 or 1))
            throw new ArgumentOutOfRangeException(nameof(value), value, "A classical bit is either 0 or 1.");

        if (body is null) throw new ArgumentNullException(nameof(body));

        var previous = _activeConditions;
        _activeConditions = [..previous, (classicalBit, value)];

        try
        {
            body(this);
        }
        finally
        {
            _activeConditions = previous;
        }
    }

    /// <summary>
    /// Reads a classical bit holding a previous measurement outcome.
    /// </summary>
    /// <param name="classicalBit">The classical bit to read.</param>
    /// <returns>The stored value, 0 or 1. Bits never written read as 0.</returns>
    public int ClassicalBit(int classicalBit)
    {
        CheckClassicalBit(classicalBit);

        return _classicalBits[classicalBit];
    }

    /// <summary>
    /// Returns the circuit to its initial state: every qubit back to |0⟩, and the gate list,
    /// initializations and classical bits cleared.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown inside a <see cref="When"/> body. Use <see cref="Reset(int)"/> there.
    /// </exception>
    public void Reset()
    {
        if (_activeConditions.Length > 0)
            throw new InvalidOperationException(
                "The whole circuit cannot be reset conditionally. Use Reset(qubit) to reset single qubits.");

        StateVector = new Complex[1 << QubitCount];
        StateVector[0] = Complex.One;

        Gates.Clear();
        Initializations.Clear();
        Array.Clear(_isQubitModified, 0, _isQubitModified.Length);
        Array.Clear(_classicalBits, 0, _classicalBits.Length);
    }

    /// <summary>
    /// Forces a single qubit back to |0⟩ mid-circuit, leaving the gates recorded so far and the
    /// classical bits alone. To clear the whole circuit, use <see cref="Reset()"/>.
    /// </summary>
    /// <param name="qubit">The index of the qubit to reset.</param>
    /// <remarks>
    /// Works like measuring the qubit, discarding the outcome, and flipping it if it was 1, so
    /// qubits entangled with it collapse at random. Can be used inside <see cref="When"/>.
    /// </remarks>
    /// <exception cref="QubitIndexOutOfRangeException">Thrown if the qubit index is out of range.</exception>
    public void Reset(int qubit) =>
        Add(new Gate { GateType = GateType.Reset, TargetQubits = [qubit] });

    /// <summary>
    /// Noise: applies X to a qubit with the given probability.
    /// </summary>
    /// <param name="qubit">The index of the qubit.</param>
    /// <param name="probability">Chance of the error, from 0 to 1.</param>
    /// <remarks>
    /// Noise is random, so this circuit's own state shows one possible history.
    /// <see cref="Simulator"/> draws again for every shot.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the probability is not in [0, 1].</exception>
    public void BitFlip(int qubit, double probability) => AddNoise(GateType.BitFlip, qubit, probability);

    /// <summary>
    /// Noise: applies Z to a qubit with the given probability, which destroys superpositions.
    /// </summary>
    /// <inheritdoc cref="BitFlip"/>
    public void PhaseFlip(int qubit, double probability) => AddNoise(GateType.PhaseFlip, qubit, probability);

    /// <summary>
    /// Noise: with the given probability, applies X, Y or Z to a qubit, each equally likely.
    /// </summary>
    /// <remarks>
    /// Some tools define the strength as the chance of replacing the qubit with a completely
    /// random one. That strength p corresponds to 0.75 * p here.
    /// </remarks>
    /// <inheritdoc cref="BitFlip"/>
    public void Depolarize(int qubit, double probability) => AddNoise(GateType.Depolarize, qubit, probability);

    /// <summary>
    /// Noise: energy loss. A qubit in |1⟩ decays to |0⟩ with the given probability, while |0⟩
    /// is unaffected.
    /// </summary>
    /// <inheritdoc cref="BitFlip"/>
    public void AmplitudeDamp(int qubit, double probability) => AddNoise(GateType.AmplitudeDamp, qubit, probability);

    private void AddNoise(GateType type, int qubit, double probability)
    {
        NoiseModel.CheckProbability(probability, nameof(probability));

        Add(new Gate { GateType = type, TargetQubits = [qubit], Parameters = [probability] });
    }

    /// <summary>
    /// Initializes the specified qubit to a predefined basis state: |0⟩, |1⟩, |+⟩, or |−⟩.
    /// This operation modifies the quantum state to reflect the chosen single-qubit state.
    /// </summary>
    /// <param name="qubit">The index of the qubit to initialize.</param>
    /// <param name="state">The desired single-qubit state to initialize to.</param>
    /// <exception cref="ArgumentException">Thrown when an unknown state is provided.</exception>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void Initialize(int qubit, State state)
    {
        var (alpha, beta) = BasisAmplitudes(state) ?? throw new ArgumentException("Unknown basis state.");

        Initialize(qubit, alpha, beta, state);
    }

    private static (Complex Alpha, Complex Beta)? BasisAmplitudes(State state) => state switch
    {
        State.Zero => (1, 0),
        State.One => (0, 1),
        State.Plus => (1 / System.Math.Sqrt(2), 1 / System.Math.Sqrt(2)),
        State.Minus => (1 / System.Math.Sqrt(2), -1 / System.Math.Sqrt(2)),
        _ => null
    };
    
    /// <summary>
    /// Initializes the specified qubit to an arbitrary single-qubit state defined by amplitudes α and β.
    /// </summary>
    /// <param name="qubit">The index of the qubit to initialize.</param>
    /// <param name="alpha">Amplitude for the |0⟩ component of the qubit.</param>
    /// <param name="beta">Amplitude for the |1⟩ component of the qubit.</param>
    /// <param name="state">
    /// Optional description of the state, used in diagrams. Ignored if it does not match the amplitudes.
    /// </param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the qubit already has a gate or measurement, or inside a
    /// <see cref="When"/> body: initialization happens before the circuit runs, so it
    /// cannot depend on a measurement.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown if the state is not normalized, i.e. |α|² + |β|² ≠ 1.
    /// </exception>
    public void Initialize(int qubit, Complex alpha, Complex beta, State state = State.Custom)
    {
        CheckQubit(qubit);

        if (_activeConditions.Length > 0)
            throw new InvalidOperationException("A qubit cannot be initialized conditionally.");

        if (_isQubitModified[qubit])
            throw new InvalidOperationException($"Qubit {qubit} has already been modified and cannot be re-initialized.");

        double normSquared = alpha.Real * alpha.Real + alpha.Imaginary * alpha.Imaginary
                             + beta.Real * beta.Real + beta.Imaginary * beta.Imaginary;

        if (!(System.Math.Abs(normSquared - 1.0) <= QuantumMath.Tolerance)) // written so that NaN fails
            throw new ArgumentException(
                $"A qubit state must be normalized: |alpha|^2 + |beta|^2 must equal 1, but was {normSquared}.");

        // Diagrams and QASM export go by the description, so a wrong one must not be kept.
        if (BasisAmplitudes(state) is not { } named
            || Complex.Abs(named.Alpha - alpha) > QuantumMath.Tolerance
            || Complex.Abs(named.Beta - beta) > QuantumMath.Tolerance)
            state = State.Custom;

        StateVector = QuantumMath.InitializeState(StateVector, qubit, alpha, beta);
        
        _isQubitModified[qubit] = true;

        InitialState initial = new InitialState()
        {
            QubitIndex = qubit,
            Alpha = alpha,
            Beta = beta,
            BasicState = state
        };
        
        Initializations.Add(initial);
    }

    /// <summary>
    /// Applies the Identity gate (I) to the specified qubit.
    /// The Identity Gate leaves the qubit's state unchanged, essentially performing no operation on it.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the Identity gate to.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void I(int qubit) =>
        ApplySingle(GateType.I, QuantumGates.I, qubit);
    
    /// <summary>
    /// Applies the Hadamard gate (H) to the specified qubit.
    /// The Hadamard gate creates a superposition of the basis states.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the Hadamard gate to.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void H(int qubit) =>
        ApplySingle(GateType.H, QuantumGates.H, qubit);

    /// <summary>
    /// Applies the Pauli-X gate (X) to the specified qubit.
    /// The Pauli-X gate flips the state of the qubit (|0> ↔ |1>).
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the Pauli-X gate to.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void X(int qubit) =>
        ApplySingle(GateType.X, QuantumGates.X, qubit);

    /// <summary>
    /// Applies the Pauli-Y gate (Y) to the specified qubit.
    /// The Pauli-Y gate performs a bit-flip followed by a phase flip on the qubit.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the Pauli-Y gate to.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void Y(int qubit) =>
        ApplySingle(GateType.Y, QuantumGates.Y, qubit);

    /// <summary>
    /// Applies the Pauli-Z gate (Z) to the specified qubit.
    /// The Pauli-Z gate applies a phase flip to the qubit (|0> ↔ |1> with a phase of -1 for |1>).
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the Pauli-Z gate to.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void Z(int qubit) =>
        ApplySingle(GateType.Z, QuantumGates.Z, qubit);

    /// <summary>
    /// Applies the S gate (phase gate) to the specified qubit.
    /// The S gate applies a phase shift of π/2 to the qubit, leaving |0⟩ unchanged and mapping |1⟩ to i·|1⟩.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the S gate to.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void S(int qubit) =>
        ApplySingle(GateType.S, QuantumGates.S, qubit);

    /// <summary>
    /// Applies the S† gate (inverse phase gate) to the specified qubit.
    /// The S† gate undoes the effect of the S gate by applying a phase shift of -π/2,
    /// leaving |0⟩ unchanged and mapping |1⟩ to -i·|1⟩.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the S† gate to.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void Sdag(int qubit) =>
        ApplySingle(GateType.Sdag, QuantumGates.Sdag, qubit);

    /// <summary>
    /// Applies the T gate (π/4 phase gate) to the specified qubit.
    /// The T gate applies a phase shift of π/4 to the qubit, leaving |0⟩ unchanged and mapping |1⟩ to e^(iπ/4)·|1⟩.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the T gate to.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void T(int qubit) =>
        ApplySingle(GateType.T, QuantumGates.T, qubit);

    /// <summary>
    /// Applies the T† gate (inverse of the T gate) to the specified qubit.
    /// The T† gate reverses the π/4 phase shift applied by the T gate,
    /// leaving |0⟩ unchanged and mapping |1⟩ to e^(-iπ/4)·|1⟩.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the T† gate to.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void Tdag(int qubit) =>
        ApplySingle(GateType.Tdag, QuantumGates.Tdag, qubit);
    
    /// <summary>
    /// Applies the Rx gate to the specified qubit.
    /// The Rx gate rotates the state of the target qubit around the x-axis of the Bloch sphere by the given angle θ.
    /// The matrix representation of the Rx gate is used to modify the qubit's state accordingly.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the Rx gate to.</param>
    /// <param name="theta">The angle (in radians) by which to rotate the qubit's state around the x-axis.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range, indicating that the specified qubit does not exist in the system.
    /// </exception>
    public void Rx(int qubit, double theta) =>
        ApplySingle(GateType.Rx, QuantumGates.Rx(theta), qubit, theta);
    
    /// <summary>
    /// Applies the Ry gate to the specified qubit.
    /// The Ry gate rotates the state of the target qubit around the y-axis of the Bloch sphere by the given angle θ.
    /// The matrix representation of the Ry gate is used to modify the qubit's state accordingly.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the Ry gate to.</param>
    /// <param name="theta">The angle (in radians) by which to rotate the qubit's state around the y-axis.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range, indicating that the specified qubit does not exist in the system.
    /// </exception>
    public void Ry(int qubit, double theta) =>
        ApplySingle(GateType.Ry, QuantumGates.Ry(theta), qubit, theta);

    /// <summary>
    /// Applies the Rz gate to the specified qubit.
    /// The Rz gate rotates the state of the target qubit around the z-axis of the Bloch sphere by the given angle θ.
    /// The matrix representation of the Rz gate is used to modify the qubit's state accordingly.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the Rz gate to.</param>
    /// <param name="theta">The angle (in radians) by which to rotate the qubit's state around the z-axis.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range, indicating that the specified qubit does not exist in the system.
    /// </exception>
    public void Rz(int qubit, double theta) =>
        ApplySingle(GateType.Rz, QuantumGates.Rz(theta), qubit, theta);
    
    /// <summary>
    /// Applies the square-root of Pauli-X gate (SX) to the specified qubit.
    /// The SX gate performs a rotation of π/2 around the X-axis on the Bloch sphere, 
    /// acting as the square root of the X (NOT) gate.
    /// When applied twice, it is equivalent to the Pauli-X gate.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the SX gate to.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void SX(int qubit) =>
        ApplySingle(GateType.SX, QuantumGates.SX, qubit);
    
    /// <summary>
    /// Applies the square-root of Pauli-Y gate (SY) to the specified qubit.
    /// The SY gate performs a rotation of π/2 around the Y-axis on the Bloch sphere, 
    /// acting as the square root of the Y gate.
    /// When applied twice, it is equivalent to the Pauli-Y gate.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the SY gate to.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void SY(int qubit) =>
        ApplySingle(GateType.SY, QuantumGates.SY, qubit);
    
    /// <summary>
    /// Applies the square-root of Pauli-Z gate (SZ), also known as the S gate, to the specified qubit.
    /// The SZ gate performs a π/2 rotation around the Z-axis on the Bloch sphere,
    /// acting as the square root of the Z gate.
    /// When applied twice, it is equivalent to the Pauli-Z gate.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the SZ gate to.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range.
    /// </exception>
    public void SZ(int qubit) =>
        ApplySingle(GateType.SZ, QuantumGates.SZ, qubit);
    
    /// <summary>
    /// Applies the U3 gate to the specified qubit.
    /// The U3 gate is the most general single-qubit gate, capable of performing any rotation
    /// on the Bloch sphere using three angles: θ (theta), φ (phi), and λ (lambda).
    /// The matrix representation of the U3 gate is used to modify the qubit's state accordingly.
    /// </summary>
    /// <param name="qubit">The index of the qubit to apply the U3 gate to.</param>
    /// <param name="theta">The rotation angle (in radians) around the x-axis and z-axis combined.</param>
    /// <param name="phi">The phase angle (in radians) applied before the rotation.</param>
    /// <param name="lambda">The phase angle (in radians) applied after the rotation.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if the qubit index is out of range, indicating that the specified qubit does not exist in the system.
    /// </exception>
    public void U3(int qubit, double theta, double phi, double lambda) =>
        ApplySingle(GateType.U3, QuantumGates.U3(theta, phi, lambda), qubit, theta, phi, lambda);
    
    /// <summary>
    /// Applies the CNOT (also called CX) gate (Controlled-NOT) to the specified qubits.
    /// The CNOT gate flips the target qubit if the control qubit is in state |1>.
    /// </summary>
    /// <param name="controlQubit">The index of the control qubit.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void CNOT(int controlQubit, int targetQubit) =>
        ApplyControlled(GateType.CNOT, QuantumGates.CNOT, targetQubit, controlQubit);

    /// <summary>
    /// Applies the CY gate (Controlled-Y) to the specified qubits.
    /// The CY gate applies the Pauli-Y operation to the target qubit if the control qubit is in state |1⟩.
    /// </summary>
    /// <param name="controlQubit">The index of the control qubit.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void CY(int controlQubit, int targetQubit) =>
        ApplyControlled(GateType.CY, QuantumGates.CY, targetQubit, controlQubit);

    /// <summary>
    /// Applies the CZ gate (Controlled-Z) to the specified qubits.
    /// The CZ gate applies the Pauli-Z operation to the target qubit if the control qubit is in state |1⟩.
    /// </summary>
    /// <param name="controlQubit">The index of the control qubit.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void CZ(int controlQubit, int targetQubit) =>
        ApplyControlled(GateType.CZ, QuantumGates.CZ, targetQubit, controlQubit);

    /// <summary>
    /// Applies the CH gate (Controlled-Hadamard) to the specified qubits.
    /// The CH gate applies the Hadamard transformation to the target qubit if the control qubit is in state |1⟩.
    /// </summary>
    /// <param name="controlQubit">The index of the control qubit.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void CH(int controlQubit, int targetQubit) =>
        ApplyControlled(GateType.CH, QuantumGates.CH, targetQubit, controlQubit);
    
    /// <summary>
    /// Applies the CRx gate (Controlled-Rx) to the specified qubits.
    /// The CRx gate applies the Rx to the target qubit if the control qubit is in state |1⟩.
    /// </summary>
    /// <param name="controlQubit">The index of the control qubit.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <param name="theta">The angle (in radians) by which to rotate the qubit's state around the x-axis.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void CRx(int controlQubit, int targetQubit, double theta) =>
        ApplyControlled(GateType.CRx, QuantumGates.CRx(theta), targetQubit, controlQubit, theta);
    
    /// <summary>
    /// Applies the CRy gate (Controlled-Ry) to the specified qubits.
    /// The CRy gate applies the Ry to the target qubit if the control qubit is in state |1⟩.
    /// </summary>
    /// <param name="controlQubit">The index of the control qubit.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <param name="theta">The angle (in radians) by which to rotate the qubit's state around the y-axis.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void CRy(int controlQubit, int targetQubit, double theta) =>
        ApplyControlled(GateType.CRy, QuantumGates.CRy(theta), targetQubit, controlQubit, theta);
    
    /// <summary>
    /// Applies the CRz gate (Controlled-Rz) to the specified qubits.
    /// The CRz gate applies the Rz to the target qubit if the control qubit is in state |1⟩.
    /// </summary>
    /// <param name="controlQubit">The index of the control qubit.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <param name="theta">The angle (in radians) by which to rotate the qubit's state around the z-axis.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void CRz(int controlQubit, int targetQubit, double theta) =>
        ApplyControlled(GateType.CRz, QuantumGates.CRz(theta), targetQubit, controlQubit, theta);
    
    /// <summary>
    /// Applies the CU3 gate to the specified qubits.
    /// The CU3 gate applies the U3 to the target qubit if the control qubit is in state |1⟩.
    /// </summary>
    /// <param name="controlQubit">The index of the control qubit.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <param name="theta">The rotation angle (in radians) around the x-axis and z-axis combined.</param>
    /// <param name="phi">The phase angle (in radians) applied before the rotation.</param>
    /// <param name="lambda">The phase angle (in radians) applied after the rotation.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void CU3(int controlQubit, int targetQubit, double theta, double phi, double lambda) =>
        ApplyControlled(GateType.CU3, QuantumGates.CU3(theta, phi, lambda), targetQubit, controlQubit, theta, phi, lambda);

    /// <summary>
    /// Applies the CP gate (controlled phase) to the specified qubits.
    /// The CP gate multiplies the amplitude by e^(iλ) when both qubits are in state |1⟩. Unlike
    /// <see cref="CRz"/> it leaves the target's |0⟩ component alone, which is what the QFT needs.
    /// </summary>
    /// <param name="controlQubit">The index of the control qubit.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <param name="lambda">The phase angle (in radians).</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void CP(int controlQubit, int targetQubit, double lambda) =>
        ApplyControlled(GateType.CP, QuantumGates.CP(lambda), targetQubit, controlQubit, lambda);

    /// <summary>
    /// Applies a multi-controlled X gate, which flips the target qubit if every control qubit
    /// is in state |1⟩. One control is a <see cref="CNOT"/> and two are a <see cref="Toffoli"/>.
    /// </summary>
    /// <param name="controlQubits">The indices of the control qubits, at least one.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <exception cref="ArgumentException">
    /// Thrown if there are no control qubits, or if any qubit is repeated.
    /// </exception>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void MCX(int[] controlQubits, int targetQubit)
    {
        CheckHasControls(controlQubits);

        if (controlQubits.Length == 1)
            CNOT(controlQubits[0], targetQubit);
        else if (controlQubits.Length == 2)
            Toffoli(controlQubits[0], controlQubits[1], targetQubit);
        else
            Add(new Gate
            {
                GateType = GateType.MCX,
                Matrix = QuantumGates.X,
                TargetQubits = [targetQubit],
                ControlQubits = (int[])controlQubits.Clone()
            });
    }

    /// <summary>
    /// Applies a multi-controlled Z gate, which flips the phase of the state in which every
    /// control qubit and the target are |1⟩. One control is a <see cref="CZ"/>.
    /// </summary>
    /// <param name="controlQubits">The indices of the control qubits, at least one.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <exception cref="ArgumentException">
    /// Thrown if there are no control qubits, or if any qubit is repeated.
    /// </exception>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void MCZ(int[] controlQubits, int targetQubit)
    {
        CheckHasControls(controlQubits);

        if (controlQubits.Length == 1)
            CZ(controlQubits[0], targetQubit);
        else
            Add(new Gate
            {
                GateType = GateType.MCZ,
                Matrix = QuantumGates.Z,
                TargetQubits = [targetQubit],
                ControlQubits = (int[])controlQubits.Clone()
            });
    }

    /// <summary>
    /// Applies the SWAP gate to the specified qubits, exchanging their states.
    /// </summary>
    /// <param name="firstQubit">The index of the first qubit.</param>
    /// <param name="secondQubit">The index of the second qubit.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void SWAP(int firstQubit, int secondQubit) =>
        Add(new Gate
        {
            GateType = GateType.SWAP,
            Matrix = QuantumGates.SWAP,
            TargetQubits = [secondQubit, firstQubit]
        });

    /// <summary>
    /// Applies the Toffoli(CCX) gate (Controlled-Controlled-NOT) to the specified qubits.
    /// The Toffoli gate flips the target qubit if both control qubits are in state |1⟩.
    /// </summary>
    /// <param name="firstControlQubit">The index of the first control qubit.</param>
    /// <param name="secondControlQubit">The index of the second control qubit.</param>
    /// <param name="targetQubit">The index of the target qubit to be flipped.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void Toffoli(int firstControlQubit, int secondControlQubit, int targetQubit) =>
        Add(new Gate
        {
            GateType = GateType.Toffoli,
            Matrix = QuantumGates.Toffoli,
            TargetQubits = [targetQubit],
            ControlQubits = [secondControlQubit, firstControlQubit]
        });

    /// <summary>
    /// Applies the Fredkin gate (Controlled-SWAP) to the specified qubits.
    /// The Fredkin gate swaps the two target qubits if the control qubit is in state |1⟩.
    /// </summary>
    /// <param name="controlQubit">The index of the control qubit.</param>
    /// <param name="firstTargetQubit">The index of the first target qubit to be swapped.</param>
    /// <param name="secondTargetQubit">The index of the second target qubit to be swapped.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown if any of the qubit indices are out of range.
    /// </exception>
    public void Fredkin(int controlQubit, int firstTargetQubit, int secondTargetQubit) =>
        Add(new Gate
        {
            GateType = GateType.Fredkin,
            Matrix = QuantumGates.Fredkin,
            TargetQubits = [secondTargetQubit, firstTargetQubit],
            ControlQubits = [controlQubit]
        });

    /// <summary>
    /// Applies a custom quantum gate defined by a unitary matrix to the specified target qubits.
    /// </summary>
    /// <param name="matrix">
    /// A unitary matrix of size 2ⁿ×2ⁿ representing the quantum operation, where n is the number of target qubits (1 to 4).
    /// </param>
    /// <param name="qubits">
    /// Indices of the target qubits to which the custom gate is applied. Must contain 1 to 4 distinct qubit indices.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown if the number of qubits is not between 1 and 4, if qubit indices are not distinct,
    /// if the matrix dimensions do not match 2ⁿ×2ⁿ, or if the matrix is not unitary.
    /// </exception>
    public void Custom(Complex[,] matrix, params int[] qubits)
    {
        if (matrix is null) throw new ArgumentNullException(nameof(matrix));
        if (qubits is null) throw new ArgumentNullException(nameof(qubits));

        int numQubits = qubits.Length;
        if (numQubits < 1 || numQubits > 4)
        {
            throw new ArgumentException("Custom gate can only be applied to 1 to 4 qubits.");
        }

        int expectedMatrixSize = 1 << numQubits; // 2^n
        if (matrix.GetLength(0) != expectedMatrixSize || matrix.GetLength(1) != expectedMatrixSize)
        {
            throw new ArgumentException($"Matrix size must be {expectedMatrixSize}x{expectedMatrixSize} for {numQubits} qubits.");
        }
        
        if (!QuantumMath.IsUnitary(matrix))
        {
            throw new ArgumentException("The provided matrix is not unitary.");
        }
        
        // Copied, so that the caller editing their arrays later cannot change the circuit.
        Add(new Gate
        {
            GateType = GateType.Custom,
            Matrix = (Complex[,])matrix.Clone(),
            TargetQubits = (int[])qubits.Clone()
        });
    }

    /// <summary>
    /// Appends every gate and measurement of another circuit to this one, qubit for qubit.
    /// </summary>
    /// <param name="circuit">
    /// The circuit to append, which is left unchanged. It may have fewer qubits and classical
    /// bits than this one.
    /// </param>
    /// <remarks>
    /// Inside a <see cref="When"/> body the appended gates become conditional like any others.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Thrown if the circuit has more qubits or classical bits than this one.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the circuit initializes a qubit that already has gates here.
    /// </exception>
    public void Append(QuantumCircuit circuit)
    {
        if (circuit is null) throw new ArgumentNullException(nameof(circuit));

        if (circuit.QubitCount > QubitCount)
            throw new ArgumentException(
                $"Cannot append a {circuit.QubitCount} qubit circuit to a {QubitCount} qubit circuit.", nameof(circuit));

        if (circuit.ClassicalBitCount > ClassicalBitCount)
            throw new ArgumentException(
                $"Cannot append a circuit with {circuit.ClassicalBitCount} classical bits to one with {ClassicalBitCount}.",
                nameof(circuit));

        // Checked before anything is applied, so a failed append leaves this circuit alone.
        foreach (var init in circuit.Initializations)
        {
            if (_isQubitModified[init.QubitIndex])
                throw new InvalidOperationException(
                    $"Cannot append a circuit that initializes qubit {init.QubitIndex}, which has already been modified.");
        }

        foreach (var init in circuit.Initializations)
            Initialize(init.QubitIndex, init.Alpha, init.Beta, init.BasicState);

        // Copied first, so that a circuit can be appended to itself.
        foreach (Gate gate in circuit.Gates.ToArray())
            Add(gate);
    }

    /// <summary>
    /// Builds the circuit that undoes this one: every gate inverted, in reverse order.
    /// </summary>
    /// <returns>A new circuit; this one is left unchanged.</returns>
    /// <example>
    /// The inverse QFT:
    /// <code>
    /// var qft = new QuantumCircuit(3);
    /// qft.QFT();
    /// qc.Append(qft.Inverse());
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the circuit contains a measurement, a qubit reset, noise or an initialized qubit, none of which
    /// can be undone.
    /// </exception>
    public QuantumCircuit Inverse()
    {
        if (Initializations.Count > 0)
            throw new InvalidOperationException(
                "A circuit with initialized qubits cannot be inverted. Prepare the state with gates instead.");

        QuantumCircuit inverse = new(QubitCount, ClassicalBitCount) { RandomSource = RandomSource };

        foreach (Gate gate in Enumerable.Reverse(Gates))
        foreach (Gate undo in gate.Inverse())
            inverse.Add(undo);

        return inverse;
    }

    /// <summary>
    /// Largest circuit <see cref="ToUnitary"/> accepts. Its matrix has 4^n entries, 256 MB at 12 qubits.
    /// </summary>
    private const int MaxUnitaryQubits = 12;

    /// <summary>
    /// The matrix of the whole circuit, for example to check that two circuits do the same thing.
    /// </summary>
    /// <returns>
    /// A 2ⁿ×2ⁿ unitary matrix. Column j is the state the circuit turns basis state j into, with
    /// qubit 0 least significant.
    /// </returns>
    /// <remarks>
    /// <see cref="Custom"/> takes the first listed qubit as most significant, so pass the qubits
    /// highest first to apply the matrix with it.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the circuit has initialized qubits, measurements, resets, noise or conditional
    /// gates, or more than 12 qubits.
    /// </exception>
    public Complex[,] ToUnitary()
    {
        if (QubitCount > MaxUnitaryQubits)
            throw new InvalidOperationException($"The matrix of more than {MaxUnitaryQubits} qubits is too large.");

        if (Initializations.Count > 0 || Gates.Any(g => g.Matrix is null || g.Conditions.Length > 0))
            throw new InvalidOperationException(
                "Only a circuit made entirely of unconditional gates has a unitary matrix.");

        int size = 1 << QubitCount;
        Complex[,] unitary = new Complex[size, size];

        for (int column = 0; column < size; column++)
        {
            Complex[] state = new Complex[size];
            state[column] = Complex.One;

            foreach (Gate gate in Gates)
                QuantumMath.ApplyGate(state, gate);

            for (int row = 0; row < size; row++)
                unitary[row, column] = state[row];
        }

        return unitary;
    }

    /// <summary>
    /// Returns a dictionary mapping each basis state (as a bitstring) to its corresponding 
    /// probability amplitude squared (i.e., the measurement probability).
    /// 
    /// The keys are binary strings representing computational basis states (e.g., "00", "11"),
    /// and the values are real numbers in [0, 1], summing to ~1 (within numerical precision).
    /// Only basis states with non-negligible probabilities (greater than 1e-12) are included.
    /// </summary>
    /// <returns>
    /// A dictionary where keys are basis states (bitstrings) and values are their probabilities.
    /// </returns>
    public Dictionary<string, double> GetProbabilities()
    {
        var result = new Dictionary<string, double>();

        for (int i = 0; i < StateVector.Length; i++)
        {
            double prob = StateVector[i].Magnitude * StateVector[i].Magnitude;
            if (prob > 1e-12) // ignore near-zero probabilities
            {
                string bitstring = Convert.ToString(i, 2).PadLeft(QubitCount, '0');
                result[bitstring] = prob;
            }
        }

        return result;
    }

    /// <summary>
    /// Converts a quantum state vector represented as an array of complex numbers into a string representation.
    /// The format of the string is: a |00⟩ + b |01⟩ + c |10⟩ + d |11⟩, where the coefficients are complex numbers.
    /// </summary>
    /// <returns>A string representation of the quantum state vector in the form: a |00⟩ + b |01⟩ + c |10⟩ + d |11⟩.</returns>
    public override string ToString()
    {
        StringBuilder sb = new StringBuilder();

        bool any = false;
        
        for (int i = 0; i < StateVector.Length; i++)
        {
            double realPart = StateVector[i].Real;
            double imaginaryPart = StateVector[i].Imaginary;
            
            string amplitude = Helpers.FormatComplex(realPart, imaginaryPart);
            
            if (string.IsNullOrEmpty(amplitude)) continue;

            string binaryState = Convert.ToString(i, 2).PadLeft(QubitCount, '0');
            
            if (any) sb.Append(" + ");
            if(amplitude == "1") amplitude = string.Empty;
            if (amplitude.Contains(" ")) amplitude = $"({amplitude})"; // both a real and an imaginary part
            
            sb.Append(amplitude + "|" + binaryState + ">");
            any = true;
        }

        return sb.ToString();
    }
    
    /// <summary>
    /// Validates, records and applies a single-qubit gate. Shared by every one-qubit
    /// gate method, which are otherwise identical apart from their type and matrix.
    /// </summary>
    /// <param name="type">The gate type, recorded for replay and for drawing.</param>
    /// <param name="matrix">The 2x2 unitary matrix representing the gate.</param>
    /// <param name="qubit">The index of the qubit to apply the gate to.</param>
    /// <param name="parameters">Angles the gate was built from, for parameterized gates.</param>
    private void ApplySingle(GateType type, Complex[,] matrix, int qubit, params double[] parameters) =>
        Add(new Gate
        {
            GateType = type,
            Matrix = matrix,
            TargetQubits = [qubit],
            Parameters = parameters
        });

    /// <summary>
    /// Validates and records a gate or measurement, then runs it on the live state if the
    /// conditions in force hold. Everything that acts on the circuit goes through here.
    /// </summary>
    internal void Add(Gate gate)
    {
        int[] qubits = gate.ControlQubits.Concat(gate.TargetQubits).ToArray();

        foreach (int qubit in qubits)
            CheckQubit(qubit);

        CheckIfDifferentQubits(qubits);

        // One such angle would turn the whole state into NaN.
        if (gate.Parameters.Any(p => double.IsNaN(p) || double.IsInfinity(p)))
            throw new ArgumentException($"Gate {gate.GateType} needs finite angles.");

        if (_activeConditions.Length > 0)
            gate = gate with { Conditions = [.._activeConditions, ..gate.Conditions] };

        Gates.Add(gate);

        // Marked even if the gate is skipped below: a simulated shot may still run it, and
        // initializations are replayed before every gate.
        foreach (int qubit in qubits)
            _isQubitModified[qubit] = true;

        Simulator.Execute(gate, StateVector, _classicalBits, RandomSource);
    }

    /// <summary>
    /// Validates, records and applies a two-qubit controlled gate. Shared by every
    /// controlled gate method.
    /// </summary>
    /// <param name="type">The gate type, recorded for replay and for drawing.</param>
    /// <param name="matrix">The 4x4 unitary matrix representing the gate.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <param name="controlQubit">The index of the control qubit.</param>
    /// <param name="parameters">Angles the gate was built from, for parameterized gates.</param>
    private void ApplyControlled(GateType type, Complex[,] matrix, int targetQubit, int controlQubit,
        params double[] parameters) =>
        Add(new Gate
        {
            GateType = type,
            Matrix = matrix,
            TargetQubits = [targetQubit],
            ControlQubits = [controlQubit],
            Parameters = parameters
        });

    /// <summary>
    /// Checks that a multi-controlled gate was given at least one control qubit.
    /// </summary>
    private static void CheckHasControls(int[] controlQubits)
    {
        if (controlQubits is null) throw new ArgumentNullException(nameof(controlQubits));

        if (controlQubits.Length == 0)
            throw new ArgumentException("At least one control qubit is required.", nameof(controlQubits));
    }

    /// <summary>
    /// Checks if the specified qubit index is within the valid range [0, QubitCount).
    /// Throws a <see cref="QubitIndexOutOfRangeException"/> if the index is out of range.
    /// </summary>
    /// <param name="qubit">The index of the qubit to check.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown when the qubit index is less than 0 or greater than or equal to <see cref="QubitCount"/>.
    /// </exception>
    private void CheckQubit(int qubit)
    {
        if (qubit < 0 || qubit >= QubitCount)
            throw new QubitIndexOutOfRangeException($"Invalid index ({qubit}): qubit index must be between [0 and {QubitCount})");
    }

    /// <summary>
    /// Checks that a classical bit index is within the valid range [0, ClassicalBitCount).
    /// </summary>
    /// <param name="classicalBit">The index of the classical bit to check.</param>
    /// <exception cref="QubitIndexOutOfRangeException">
    /// Thrown when the index is outside the register.
    /// </exception>
    private void CheckClassicalBit(int classicalBit)
    {
        if (classicalBit < 0 || classicalBit >= ClassicalBitCount)
            throw new QubitIndexOutOfRangeException(
                $"Invalid index ({classicalBit}): classical bit index must be between [0 and {ClassicalBitCount})");
    }
    
    /// <summary>
    /// Checks if all qubits in the provided array are distinct.
    /// This method ensures that the user applies quantum gates to different qubits, 
    /// and throws an exception if any qubit is repeated in the array.
    /// </summary>
    /// <param name="qubits">An array of qubits to apply quantum gate to.</param>
    /// <exception cref="ArgumentException">Thrown when a duplicate qubit is found in the array, indicating that the gate would be applied to the same qubit at different positions.</exception>
    private void CheckIfDifferentQubits(int[] qubits)
    {
        HashSet<int> seen = new HashSet<int>();
    
        foreach (int qubit in qubits)
        {
            if (!seen.Add(qubit))
                throw new ArgumentException("Every gate argument must be a different Qubit");
        }
    }
}
