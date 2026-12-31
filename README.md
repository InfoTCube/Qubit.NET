<img src="https://raw.githubusercontent.com/InfoTCube/Qubit.NET/main/img/qubitnet.png" alt="Qubit.NET logo" width="420"/>

# Qubit.NET

# 🧠 C# Quantum Computing Simulation Library

[![NuGet](https://img.shields.io/nuget/v/Qubit.NET.svg)](https://www.nuget.org/packages/Qubit.NET/)
[![Downloads](https://img.shields.io/nuget/dt/Qubit.NET.svg)](https://www.nuget.org/packages/Qubit.NET/)
[![CI](https://github.com/InfoTCube/Qubit.NET/actions/workflows/ci.yml/badge.svg)](https://github.com/InfoTCube/Qubit.NET/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

**Qubit.NET** is a lightweight quantum circuit simulation library written in C#. It lets you build quantum circuits, initialize qubits, apply common quantum gates, and measure results — all on a classical computer. Perfect for learning, prototyping, or integrating quantum logic into .NET applications.

The state vector holds 2ⁿ complex amplitudes, so memory is the limit: **20 qubits ≈ 16 MB, 24 ≈ 256 MB, 26 ≈ 1 GB** (the hard ceiling, set by the CLR's 2 GB single-array limit).

---

### 📥 Install

```bash
dotnet add package Qubit.NET
```

Zero dependencies. Targets **.NET Standard 2.0 / 2.1**, **.NET 8** and **.NET 10**, so it’s
also usable from .NET Framework 4.6.1+, Mono and Godot.

### 🎮 Unity

Qubit.NET ships `netstandard2.0` and `netstandard2.1` builds, so it works in Unity 2018 and later. Either install it
through [NuGetForUnity](https://github.com/GlitchEnzo/NuGetForUnity), or drop
`lib/netstandard2.1/Qubit.NET.dll` from the package into `Assets/Plugins/`.

Unity has no `Console`, so use the string-returning APIs:

```csharp
Debug.Log(qc.ToDiagram());                     // instead of qc.Draw()
Debug.Log(QuantumGates.Format(QuantumGates.H)); // instead of QuantumGates.Print(...)
```

---

## 🚀 Quick Start

```csharp
using Qubit.NET;

//qubits are created in 0 state
var qc = new QuantumCircuit(2);

// Apply Hadamard to qubit 0
qc.H(0);

// Apply CNOT (qubit 0 → control, qubit 1 → target)
qc.CNOT(0, 1);

// Draw a circuit
qc.Draw();

// Measure full state
Console.WriteLine($"Measured: {qc.Measure()}"); // Possible: 00 or 11
```

`Draw()` prints a colored ASCII diagram to the console — `ToDiagram()` returns the same
thing as a string:

```
q2 (0): ───────────[+]──[X]──[M]─
                    |    |    |
q1 (0): ──────[+]───@────|───[M]─
               |    |    |    |
q0 (0): ─[H]───@────@───[X]──[M]─
```

---

## 🧰 Features

### 🧩 Qubit Initialization

You can initialize any qubit to one of the predefined basis states:

- `|0⟩` → `State.Zero`
- `|1⟩` → `State.One`
- `|+⟩` → `State.Plus`
- `|−⟩` → `State.Minus`

```csharp
qc.Initialize(0, State.Minus);
```

or in any custom state, given as amplitudes α and β:

```csharp
// |ψ⟩ = (|0⟩ + i|1⟩) / √2
qc.Initialize(0, new Complex(1 / Math.Sqrt(2), 0), new Complex(0, 1 / Math.Sqrt(2)));
```

> ⚠️ The state must be normalized — `|α|² + |β|² = 1` — or an `ArgumentException` is thrown.

> ⚠️ Initialization can only be done **before any gate or measurement is applied** to that qubit.  
> This is internally tracked using a private `_isQubitModified` array.

---

### 🌀 Gate Application

Qubit.NET includes several built-in quantum gates:

#### ✅ Single-Qubit Gates

| Method           | Description                             |
|------------------|-----------------------------------------|
| `I(q)`           | Identity                                |
| `H(q)`           | Hadamard                                |
| `X(q)`           | Pauli-X (NOT)                           |
| `Y(q)`           | Pauli-Y                                 |
| `Z(q)`           | Pauli-Z                                 |
| `S(q)`           | Phase gate (√Z)                         |
| `Sdag(q)`        | Conjugate transpose of S (S†)           |
| `T(q)`           | T gate (fourth root of Z)               |
| `Tdag(q)`        | Conjugate transpose of T (T†)           |
| `Rx(q, θ)`       | Rotation around X-axis by angle θ       |
| `Ry(q, θ)`       | Rotation around Y-axis by angle θ       |
| `Rz(q, θ)`       | Rotation around Z-axis by angle θ       |
| `SX(q)`          | Square-root of Pauli-X (√X)             |
| `SY(q)`          | Square-root of Pauli-Y (√Y)             |
| `SZ(q)`          | Square-root of Pauli-Z (√Z), aka S gate |
| `U3(q, θ, φ, λ)` | General single-qubit rotation gate      |

```csharp
qc.H(0);
qc.X(1);
```

#### ✅ Two-Qubit Gates

| Method               | Description                 |
|----------------------|-----------------------------|
| `CNOT(c, t)`         | Controlled-NOT gate         |
| `CY(c, t)`           | Controlled-Y gate           |
| `CZ(c, t)`           | Controlled-Z gate           |
| `CH(c, t)`           | Controlled-Hadamard gate    |
| `CRx(c, t, θ)`       | Controlled-Rx gate          |
| `CRy(c, t, θ)`       | Controlled-Ry gate          |
| `CRz(c, t, θ)`       | Controlled-Rz gate          |
| `CU3(c, t, θ, φ, λ)` | Controlled-U3 gate          |
| `CP(c, t, λ)`        | Controlled phase gate       |
| `SWAP(q1, q2)`       | SWAP gate (exchanges qubits)|

```csharp
qc.CNOT(0, 1);
```

#### ✅ Three-Qubit Gates

| Method           | Description               |
|------------------|---------------------------|
| `Toffoli(c1, c2, t)` | Toffoli (CC-NOT) gate |
| `Fredkin(c, t1, t2)` | Fredkin (C-SWAP) gate |

```csharp
qc.Toffoli(0, 1, 2);
qc.Fredkin(0, 1, 2);
```

#### ✅ Multi-Controlled Gates

| Method             | Description                                      |
|--------------------|--------------------------------------------------|
| `MCX(controls, t)` | Flips the target if every control is `\|1⟩`      |
| `MCZ(controls, t)` | Flips the phase if every control and the target are `\|1⟩` |

```csharp
qc.MCX([0, 1, 2], 3);
```

#### ✅ Custom Gate Support

You can define custom gates for 1-4 qubits.
Remember that the matrix must be a square matrix of size 2^n x 2^n, where n is number of qubits involved.
The matrix must be unitary — 𝑈†𝑈 = 𝐼

```csharp
// Equivalent to CNOT(0, 1)

var cx = new Complex[,]
{
    { 1, 0, 0, 0 },
    { 0, 1, 0, 0 },
    { 0, 0, 0, 1 },
    { 0, 0, 1, 0 }
};

qc.Custom(cx, 0, 1);
```

---

### 🔁 Composing circuits

`Append` adds another circuit's gates to this one, and `Inverse` builds the circuit that
undoes it. Together they give you the inverse QFT, and with it phase estimation:

```csharp
var qft = new QuantumCircuit(3);
qft.QFT();

qc.Append(qft.Inverse());
```

Circuits containing measurements or initialized qubits cannot be inverted.

`ToUnitary` returns the matrix of a whole circuit of up to 12 qubits, for example to check that
two circuits do the same thing:

```csharp
Complex[,] matrix = qft.ToUnitary();
```

---

### 📏 Measurement

Measure the entire quantum system and get a classical bitstring (e.g. `"00"`, `"11"`).
You can get one result using basic vector state real-time simulator. You can also perform partial measurements to observe only selected qubits, yielding a shorter bitstring corresponding to the measured subset - the bits in the result are ordered exactly as the qubit indices are listed in the argument.

```csharp
string result = qc.Measure();

string result = qc.Measure(0, 2);
```

The measurement collapses the quantum state probabilistically based on the amplitudes.

---

### ⚙️ Simulation

The `Simulator` class provides functionality to simulate quantum circuits and measure the results. It allows you to run a quantum circuit multiple times and analyze the measurement outcomes. It returns an array of measurments for each `qc.Measure()`

#### Example:

```csharp
QuantumCircuit qc = new QuantumCircuit(2);
qc.H(0);
qc.CNOT(0, 1);
qc.Measure();

MeasurementResult result = Simulator.Run(qc, 1000)[0];

Console.WriteLine(result);                    // {'00': 512, '11': 488}
Console.WriteLine(result.Counts["00"]);       // 512
Console.WriteLine(result.Probability("11"));  // 0.488
Console.WriteLine(result.MostFrequent);       // 00
Console.WriteLine(result.Shots);              // 1000
```

`Simulator.Run` never modifies the circuit you hand it, so you can run the same circuit as
many times as you like.

---

### 🌫️ Noise

Real quantum hardware makes mistakes. Pass a `NoiseModel` to see how a circuit holds up. The
circuit itself stays clean, so you can compare it with the ideal run:

```csharp
var noise = new NoiseModel
{
    Depolarizing = 0.01,   // after every gate, on each qubit it touches
    ReadoutError = 0.02    // each measured bit is reported wrong this often
};

var ideal = Simulator.Run(qc, 1000)[0];
var noisy = Simulator.Run(qc, 1000, noise)[0];
```

You can also place errors by hand:

```csharp
qc.BitFlip(0, 0.1);         // X with probability 0.1
qc.PhaseFlip(0, 0.1);       // Z with probability 0.1
qc.Depolarize(0, 0.1);      // X, Y or Z, equally likely, with probability 0.1
qc.AmplitudeDamp(0, 0.1);   // |1⟩ decays to |0⟩ with probability 0.1
```

Every shot draws its own errors, while the circuit's live state shows just one possible history.
For an expectation value, average over shots:

```csharp
double zz = Simulator.Expectation(qc, "ZZ", 10000, noise);
```

OpenQASM 2.0 cannot express noise, so circuits with hand-placed errors cannot be exported.

---

### 🔀 Classical bits and feedforward

Measuring writes into a classical bit — one per qubit, so measuring qubit `q` fills bit `q`
unless you say otherwise with `MeasureInto`. `When` then conditions later gates on that bit,
which is what mid-circuit measurement and error correction need.

```csharp
qc.MeasureInto(qubit: 0, classicalBit: 0);
qc.When(classicalBit: 0, value: 1, c => c.X(2));   // X(2) runs only if bit 0 came out 1
```

Conditional gates are always *recorded*, so `Simulator.Run` re-evaluates the condition on
every shot against that shot's own outcomes. Nested `When` bodies run only if every enclosing
condition holds.

A circuit has one classical bit per qubit. If you measure the same qubit repeatedly, ask for
more:

```csharp
var qc = new QuantumCircuit(3, 10);   // 3 qubits, 10 classical bits
```

`Reset(qubit)` returns a single qubit to |0⟩ mid-circuit so it can be reused, for example as
an error-correction ancilla. `Reset()` without arguments clears the whole circuit.

```csharp
qc.Reset(2);
```

Quantum teleportation in full:

```csharp
var qc = new QuantumCircuit(3);

qc.Ry(0, theta);        // the message on qubit 0

qc.H(1);                // entangle qubits 1 and 2
qc.CNOT(1, 2);

qc.CNOT(0, 1);          // Bell-basis measurement of qubits 0 and 1
qc.H(0);
qc.MeasureInto(0, 0);
qc.MeasureInto(1, 1);

qc.When(1, 1, c => c.X(2));   // corrections
qc.When(0, 1, c => c.Z(2));

// qubit 2 now holds the state qubit 0 started in
```

> Qubit.NET deliberately has no separate `ClassicalRegister` type. The classical register in
> Qiskit exists mainly to express feedforward and result layout; `When` and `MeasureInto`
> cover both without making every circuit declare two registers up front.

---

 ### 🎲 Randomness source

Qubit.NET uses a pluggable randomness system through the IRandomSource interface. By default, it uses a pseudo-random generator (PseudoRandomSource). You can swap this out for your custom implementation.

```csharp
using Qubit.NET.Utilities;

public class FixedRandomSource : IRandomSource
{
    public double NextDouble() => 0.42; // Always returns the same value
}
```

Then you can use it in QuantumCircuit:

```csharp
QuantumCircuit qc = new QuantumCircuit(2);
qc.RandomSource = new FixedRandomSource();
```

For reproducible runs, seed the default generator:

```csharp
qc.RandomSource = new PseudoRandomSource(42);
```

### 🧪 Built-in algorithms

```csharp
using Qubit.NET.Circuits;

// Grover search: finds the marked item in O(sqrt(N))
var grover = Algorithms.Grover(2, c => c.CZ(0, 1));   // marks |11>
Console.WriteLine(grover.ToHistogram());              // 11 | ####...####  1.000

// Bernstein-Vazirani: recovers a hidden bit string in a single query
var bv = Algorithms.BernsteinVazirani([true, false, true]);
Console.WriteLine(bv.Measure(2, 1, 0));               // 101

// Deutsch-Jozsa, teleportation, superdense coding, QFT
var dj = Algorithms.DeutschJozsa(3, c => c.CNOT(0, 3));
var tp = Algorithms.Teleportation(c => c.Ry(0, 0.9));
var sd = Algorithms.SuperdenseCoding(true, false);

qc.QFT();   // Quantum Fourier Transform, in place

// Phase estimation: finds the phase of a T gate, 1/8, using 3 counting qubits
var qpe = Algorithms.PhaseEstimation(3, 1,
    prepare: c => c.X(3),
    controlledUnitary: (c, control) => c.CP(control, 3, Math.PI / 4));
Console.WriteLine(qpe.Measure(2, 1, 0));              // 001
```

Plus `BellStates.PhiPlus/PhiMinus/PsiPlus/PsiMinus/GHZ()`.

---

### 📤 OpenQASM export

Export to OpenQASM 2.0 and run your circuit on real hardware through Qiskit or IBM Quantum:

```csharp
using Qubit.NET.Export;

File.WriteAllText("teleport.qasm", Algorithms.Teleportation(c => c.Ry(0, 0.9)).ToQasm());
```

```qasm
OPENQASM 2.0;
include "qelib1.inc";

qreg q[3];
creg c0[1];
creg c1[1];
creg c2[1];

ry(0.9) q[0];
h q[1];
cx q[1],q[2];
cx q[0],q[1];
h q[0];
measure q[0] -> c0[0];
measure q[1] -> c1[0];
if (c1==1) x q[2];
if (c0==1) z q[2];
```

```python
# Qiskit
qc = QuantumCircuit.from_qasm_file("teleport.qasm")
```

OpenQASM 2.0 conditions compare a whole register, so circuits using `When` export one
register per classical bit. All others export a single `creg c[n]`.

### 📥 OpenQASM import

Load OpenQASM 2.0 circuits, including those saved by Qiskit:

```csharp
using Qubit.NET.Import;

QuantumCircuit qc = QasmImporter.FromQasm(File.ReadAllText("circuit.qasm"));
```

```python
# Qiskit
from qiskit import qasm2
qasm2.dump(qc, "circuit.qasm")
```

Gates defined in the file are expanded, barriers are ignored, and measurements that directly
follow each other are counted together, highest classical bit first. A mistake in the file
throws a `FormatException` with its line number. OpenQASM 3 is not supported.

---

### 📊 Inspecting the state

```csharp
using Qubit.NET.Visualization;

var (x, y, z) = qc.BlochVector(0);   // Bloch sphere coordinates — drive a Unity gizmo
qc.QubitProbability(0);              // P(qubit 0 = |1>), tracing out the rest
Console.WriteLine(qc.ToHistogram()); // ASCII bar chart of outcome probabilities
qc.EntanglementEntropy(0, 1);        // bits of entanglement between qubits 0, 1 and the rest
qc.Expectation("ZZI");               // exact ⟨Z⊗Z⊗I⟩, one letter per qubit, the last on qubit 0
```

A qubit entangled with others sits inside the sphere — maximally entangled means the
origin, which makes entanglement something you can actually *see*.

---

## ⚡ Performance

Gates are applied in place, so a circuit allocates one state vector regardless of how many
gates you apply, and gate application is parallelized above ~16 qubits.

| Circuit                    | 16 qubits | 20 qubits | 22 qubits |
|----------------------------|----------:|----------:|----------:|
| Hadamard on every qubit    |    2.2 ms |     38 ms |    146 ms |
| GHZ (H + CNOT chain)       |    1.9 ms |     39 ms |    151 ms |
| Measure all qubits         |    3.1 ms |     50 ms |    187 ms |

<sub>BenchmarkDotNet, .NET 10, AMD Ryzen 5 PRO 4650U. Reproduce with
`dotnet run -c Release --project benchmarks/Qubit.NET.Benchmarks`.</sub>

Memory is the real limit — the state vector holds 2ⁿ complex amplitudes at 16 bytes each:

| Qubits | State vector |
|-------:|-------------:|
|     16 |         1 MB |
|     20 |        16 MB |
|     24 |       256 MB |
|     26 |    1 GB (max) |

---

## 📌 Future Roadmap

- [x] Circuit export in QASM
- [x] Mid-circuit measurement and classical feedforward
- [x] Bloch sphere coordinates and probability histograms
- [x] Built-in algorithms (Grover, Deutsch–Jozsa, Bernstein–Vazirani, QFT, teleportation)
- [x] Entanglement entropy measurements
- [x] Multi-controlled gates and circuit inverses
- [x] Pauli expectation values and mid-circuit qubit reset
- [x] Noise simulation (bit and phase flips, depolarizing, damping, readout errors)
- [x] QASM import
- [x] Phase estimation and circuit matrices

### ⚠️ 2.0.0: more simulators, with breaking changes

Everything currently runs on a state vector, which stops at 26 qubits. Version 2.0.0 will
rework the core so that circuits can run on other simulators too. That needs **breaking
changes**, mainly around `StateVector`, what `Measure()` returns while a circuit is being
built, and what gate methods return. They will be kept as small as possible and listed in the [changelog](CHANGELOG.md).

- [ ] **Stabilizer simulator**: hundreds of qubits for Clifford circuits, such as error correction
- [ ] **Chainable gates**: `qc.H(0).CNOT(0, 1)`
- [ ] **Named measurement results**, instead of finding them by position

To stay on 1.x until you are ready, use the version range `[1.3.0,2.0.0)` in your project file.

### After 2.0.0

Plans rather than promises, in no fixed order:

- [ ] **Density matrix simulator**: exact results for noisy circuits, without averaging over shots
- [ ] **Observables and variational circuits**: sums of Pauli terms, adjustable parameters and gradients, for VQE and QAOA
- [ ] **SVG circuit diagrams**
- [ ] **Circuit optimizer**, with depth and gate counts
- [ ] **More algorithms**: error-correction codes, QAOA for MaxCut, and Shor for small numbers
- [ ] **More gates**: `P`, `RXX`, `RYY`, `RZZ`, `iSWAP`, and controls on any gate
- [ ] Maybe more simulators, such as matrix product states for large circuits with little entanglement
- [ ] **Unity sample** with an interactive Bloch sphere
- [ ] **Browser playground** to try circuits without installing anything
- [ ] **.NET notebook support**: diagrams and histograms that display by themselves

---

## 💡 Contributions

Pull requests, suggestions, and feature requests are welcome!  
Feel free to fork and extend the library.

---

## 👤 Author

Created by **Tymoteusz Marzec**  
Find me on GitHub: [@InfoTCube](https://github.com/InfoTCube)