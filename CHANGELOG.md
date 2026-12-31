# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.3.0]

### Added

- `QasmImporter.FromQasm(text)` reads OpenQASM 2.0, including the files Qiskit writes: several
  registers, gate definitions, angle expressions and conditions on whole registers. Mistakes
  are reported with their line number.
- `new QuantumCircuit(qubits, classicalBits)` for more classical bits than qubits, and
  `ClassicalBitCount`.
- `Algorithms.PhaseEstimation`.
- `QuantumCircuit.ToUnitary()`, the matrix of a whole circuit of up to 12 qubits.

### Fixed

- QASM export rounded angles to 15 digits. They are now written in full, so they read back as
  the same number.
- `Initialize` with amplitudes and a `State` that does not match them exported the wrong state to
  QASM and drew it in diagrams. Such a `State` is now ignored.
- `QFT` and `EntanglementEntropy` throw `ArgumentNullException` instead of
  `NullReferenceException` when the qubits are null.

### Performance

- Single-qubit and controlled gates are faster from 16 qubits.

## [1.2.0]

### Added

- Noise channels: `BitFlip`, `PhaseFlip`, `Depolarize` and `AmplitudeDamp`.
- `Simulator.Run(circuit, shots, noise)` with a `NoiseModel` adds noise after every gate, and
  readout errors, without changing the circuit.
- `Simulator.Expectation(circuit, "ZZI", shots)` averages an expectation value over shots, for
  circuits with noise, measurements or resets.

### Fixed

- `When` throws if the value is not 0 or 1. Such a body could never run.
- `Reset()` throws inside a `When` body, where it cleared the whole circuit and dropped the
  condition. `Reset(qubit)` still works there.
- `MeasurementResult.Probability` throws if the outcome does not fit the measurement, instead of
  returning 0.
- Null arguments to `Measure`, `Custom`, `Simulator.Run`, `RandomSource` and the copy
  constructor throw `ArgumentNullException` instead of `NullReferenceException`.
- Diagrams of circuits with more than 10 qubits were misaligned.
- `ToString()` puts brackets around amplitudes with a real and an imaginary part,
  `(0.5 + 0.5i)|00>`, and writes very small ones like `2E-5` instead of `0`.

### Performance

- Measurement, `Reset(qubit)`, `SWAP`, `Fredkin` and custom gates update the state in place, and
  in parallel from 16 qubits, instead of copying it.

## [1.1.1]

### Added

- `Expectation("ZZI")`, the exact expectation value of a Pauli string, last letter on qubit 0.
- `QuantumCircuit.Reset(qubit)` returns one qubit to |0⟩ mid-circuit. It can be conditional,
  drawn and exported to QASM. `Reset()` still clears the whole circuit.

### Fixed

- `BlochVector` returned the Y coordinate with the wrong sign: `H` then `S` now gives y = +1.
  Remove any sign flip you added to work around it.
- Gates throw `ArgumentException` on a NaN or infinite angle, and `Initialize` and `Custom` on
  NaN amplitudes or matrix entries, instead of filling the state with NaN.
- `Simulator.Run` throws `ArgumentOutOfRangeException` on a negative number of shots instead
  of returning empty results.
- The Unity `BlochVector` examples put |0⟩ at the top: Unity's up axis is Y, not Z.

### Performance

- `Simulator.Run` samples every shot from one probability table whenever only measurements
  remain, such as a `MeasureInto` per qubit, not just for a single final `Measure`.
- Shots share the simulation for as long as their measurement outcomes agree, and gates after
  the last measurement are skipped.
- As a result, seeded runs of more than one shot can give different (equally valid) counts
  than in 1.1.0.

## [1.1.0]

### Added

- `CP` (controlled phase), and `MCX` and `MCZ` with any number of controls.
- `QuantumCircuit.Append(circuit)` and `QuantumCircuit.Inverse()`.
- `EntanglementEntropy(qubits)`, the entropy in bits between any subset of qubits and the
  rest of the register.
- `new PseudoRandomSource(seed)` for reproducible runs.
- `Algorithms.Grover` works on any number of qubits rather than at most 3.

### Performance

- `Simulator.Run` samples every shot from one probability table when the circuit's only
  measurement is its last step, instead of copying the state for each shot.

### Changed

- `QFT()` without arguments treats qubit 0 as least significant, matching the bitstrings used
  everywhere else. Pass the qubits explicitly to choose another order.
- `Initialize` throws on a qubit that has already been measured, and inside a `When` body.
- QASM export of circuits with conditional gates declares a one-bit register per classical
  bit (`c0`, `c1`, …) instead of `creg c[n]`. Exporting a nested `When` throws
  `NotSupportedException`, as OpenQASM 2.0 cannot express it.
- `Simulator.Run` with zero shots returns empty results rather than an empty list.
- On Windows the test suite also runs on .NET Framework 4.8, covering the `netstandard2.0` build.
- Updated the build-time Source Link package to 10.0.111, as 8.0.0 has a known vulnerability.

### Fixed

- `When` was ignored by `SWAP`, `Toffoli`, `Fredkin`, `Custom` and `Measure`, and by
  `MeasureInto` on the live circuit. Nested `When` bodies checked only the innermost condition.
- `Simulator.Run` ran conditional gates placed before the first measurement unconditionally.
- `QFT` used controlled Rz rather than controlled phase gates, giving wrong relative phases.
- `Simulator.Run` ignored the listed qubit order when a measurement named every qubit.
- A conditional measurement skipped in some shots shifted the counts of later measurements.
- Conditional gates exported QASM that Qiskit rejects.
- Custom initial states exported to QASM as a comment, silently changing the circuit.
- `SWAP` and `Fredkin` with a repeated qubit threw but still recorded the gate.
- A random value of exactly 0 could select an impossible outcome and fill the state with NaN.
- `Custom` kept a reference to the caller's matrix, so later edits changed the circuit.
- Diagrams could draw a conditional gate level with the measurement it depends on.

## [1.0.1]

### Added

- **.NET Standard 2.0** target, reaching .NET Framework 4.6.1+, Mono, Godot and Unity
  2018–2020. The package now ships `netstandard2.0`, `netstandard2.1`, `net8.0` and `net10.0`.
- A dedicated package readme. nuget.org cannot resolve relative links, so the repository
  readme rendered there with a broken logo.

### Changed

- The package icon is now a square 512×512 image. nuget.org renders icons in a square slot,
  which letterboxed the previous 1024×363 banner.

### Fixed

- State and matrix strings used the current culture's decimal separator and printed full
  double precision, so `ToString()` returned `0,7071067811865475|00>` on any machine with a
  comma separator. Output is now culture-invariant and rounded to four decimals.
- Amplitudes that are only numerical noise are no longer printed: `H(0); H(0);` reads `|0>`
  rather than including a `1E-17` term.
- A negative imaginary part reads `0.5 - 0.5i` rather than `0.5 + -0.5i`.

## [1.0.0]

First packaged release. Qubit.NET is now installable with `dotnet add package Qubit.NET`
and usable from Unity.

### Added

- **NuGet package** with Source Link, symbol package, XML documentation and icon.
- **Multi-targeting**: `netstandard2.1` (Unity), `net8.0` and `net10.0`.
- `QuantumCircuit.ToDiagram()` — returns the ASCII circuit diagram as a string, so the
  drawer works without a console (Unity, ASP.NET, tests). `Draw()` still prints in color.
- `QuantumGates.Format(matrix)` — the string-returning counterpart of `Print`.
- `QuantumCircuit.MaxQubitCount` constant.
- **Classical bits and feedforward**: `MeasureInto(qubit, classicalBit)` stores an outcome,
  `ClassicalBit(i)` reads it back, and `When(classicalBit, value, body)` conditions gates on
  it. Plain `Measure` fills the classical bit matching each qubit it measured. This is what
  quantum teleportation, superdense coding and error correction need; there is deliberately
  no separate `ClassicalRegister` type.
- `MeasurementResult`, replacing the `(int[], int)` tuple returned by `Simulator.Run`. It
  exposes `Counts`, `Shots`, `Probability(outcome)` and `MostFrequent`.
- `QuantumCircuit.Reset()`, returning a circuit to |0…0⟩ with its gate list cleared.
- **OpenQASM 2.0 export** via `circuit.ToQasm()`, including `if (c[i]==v)` for conditional
  gates, so circuits can be loaded into Qiskit and run on real hardware.
- **Algorithms**: `Grover`, `DeutschJozsa`, `BernsteinVazirani`, `Teleportation`,
  `SuperdenseCoding` and an in-place `QFT` extension.
- **State inspection**: `BlochVector(qubit)` returns Bloch sphere coordinates (the origin
  for a maximally entangled qubit), `QubitProbability(qubit)` gives a single-qubit marginal,
  and `ToHistogram()` renders outcome probabilities as an ASCII bar chart.
- Continuous integration and a tag-driven NuGet release workflow.
- An xUnit test suite covering gate algebra, the textbook Bell and GHZ states, measurement
  statistics and collapse, circuit rendering, and a regression test for every bug below.
- XML documentation for every public gate matrix and for the `State` enum.

### Performance

- Single-qubit and controlled gates are applied **in place**. A circuit now allocates one
  state vector rather than one per gate: a 20-qubit GHZ chain went from 328 MB of
  allocations to 16 MB, and from 83 ms to 34 ms.
- Gate application is parallelized above 2¹⁶ amplitudes.
- The general multi-qubit path no longer calls `Array.IndexOf` inside its per-amplitude
  loop, and skips zero amplitudes and zero coefficients.
- Added a BenchmarkDotNet project under `benchmarks/`.

### Changed

- **Breaking**: `Simulator.Run` returns `IList<MeasurementResult>` rather than
  `IList<(int[], int)>`. `GetStringResult()` still works, and `result.ToString()` now gives
  the same text.
- **Breaking**: `Examples.Example` is now `Circuits.BellStates`.
- **Breaking**: `StateVector` may be mutated in place by gate application, so a reference
  held across a gate call is no longer a snapshot. Clone it if you need one.
- The 24 near-identical gate methods now delegate to two shared helpers, cutting
  `QuantumCircuit.cs` by roughly a third with no change to their signatures or docs.
- **Breaking**: the maximum qubit count is 26, down from a documented 30 that could never
  actually allocate (2³⁰ `Complex` values is 17 GB, and the CLR caps a single array at 2 GB).
- **Breaking**: `Initialize` now rejects unnormalized states instead of silently producing
  a non-physical one.
- **Breaking**: constructing a circuit with an invalid qubit count throws
  `ArgumentOutOfRangeException` rather than `ArgumentException`/`AggregateException`.

### Fixed

- `IsUnitary` compared floating-point values for exact equality, so every matrix built
  from `1/√2` was rejected — `qc.Custom(hadamard, 0)` threw "The provided matrix is not
  unitary." Comparisons now use a tolerance.
- `Simulator.Run` mutated the gate list of the circuit it was given, so calling it twice
  on the same circuit returned wrong results the second time.
- The copy constructor documented a deep copy but shared the gate list and modification
  flags with the original, so gates applied to a copy also affected the source circuit.
- Toffoli gates rendered their second control as a target marker in circuit diagrams.
- `GetStringResult` threw an exception when every measurement count was zero.
- State and matrix strings used the current culture's decimal separator and printed full
  double precision, so `ToString()` returned `0,7071067811865475|00>` on a machine with a
  comma separator. Output is now culture-invariant and rounded to four decimals, and
  amplitudes that are numerical noise are no longer printed at all.
- Renamed the internal `ApplayGate` to `ApplyGate`.
