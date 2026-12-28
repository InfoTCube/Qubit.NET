using System.Numerics;
using Qubit.NET.Gates;
using Qubit.NET.Utilities;

namespace Qubit.NET.Math;

/// <summary>
/// Provides quantum mathematical operations for manipulating qubit states and measurement.
/// </summary>
internal static class QuantumMath
{
    /// <summary>
    /// Absolute tolerance used when comparing floating-point results against exact
    /// values (unitarity checks, state normalization). Loose enough to absorb the
    /// rounding of irrational gate entries such as 1/sqrt(2), tight enough to reject
    /// genuinely wrong matrices.
    /// </summary>
    internal const double Tolerance = 1e-9;

    /// <summary>
    /// State vector length from which gate application is parallelized. Below this the
    /// thread pool overhead outweighs the work, so roughly 16 qubits.
    /// </summary>
    private const int ParallelThreshold = 1 << 16;

    /// <summary>
    /// Applies a recorded unitary gate to a state vector, which may be modified in place.
    /// </summary>
    /// <param name="state">The current full quantum state vector.</param>
    /// <param name="gate">The gate to apply. Its conditions are not looked at here.</param>
    /// <returns>The updated quantum state vector.</returns>
    internal static Complex[] ApplyGate(Complex[] state, Gate gate)
    {
        Complex[,] matrix = gate.Matrix
                            ?? throw new InvalidOperationException($"Gate {gate.GateType} has no matrix.");

        if (gate.TargetQubits.Length == 1)
        {
            return gate.ControlQubits.Length == 0
                ? ApplySingleQubitGate(state, matrix, gate.TargetQubits[0])
                : ApplyControlledSingleQubitGate(state, ControlledCore(matrix), gate.TargetQubits[0], gate.ControlQubits);
        }

        // Matrices are written with controls first and the first target most significant,
        // while ApplyMultiQubitGate takes the least significant qubit first.
        return ApplyMultiQubitGate(state, matrix,
            Enumerable.Reverse(gate.TargetQubits).Concat(gate.ControlQubits).ToArray());
    }

    /// <summary>
    /// The conjugate transpose of a matrix, which for a unitary matrix is its inverse.
    /// </summary>
    internal static Complex[,] Adjoint(Complex[,] matrix)
    {
        int rows = matrix.GetLength(0), cols = matrix.GetLength(1);
        Complex[,] adjoint = new Complex[cols, rows];

        for (int i = 0; i < rows; i++)
        for (int j = 0; j < cols; j++)
            adjoint[j, i] = Complex.Conjugate(matrix[i, j]);

        return adjoint;
    }

    /// <summary>
    /// Applies a single-qubit gate to a specific qubit in a multi-qubit state vector.
    /// </summary>
    /// <param name="gate">The 2x2 gate matrix.</param>
    /// <param name="state">The current full quantum state vector.</param>
    /// <param name="targetQubit">The index of the qubit to apply the gate on (0 = least significant).</param>
    /// <returns>The updated quantum state vector.</returns>
    internal static Complex[] ApplySingleQubitGate(Complex[] state, Complex[,] gate, int targetQubit)
    {
        // Power-of-two test. Written by hand rather than with BitOperations.PopCount,
        // which does not exist on netstandard2.1 (Unity).
        if (state.Length == 0 || (state.Length & (state.Length - 1)) != 0)
            throw new ArgumentException("State vector length must be a power of 2.");
        
        if (gate.GetLength(0) != 2 || gate.GetLength(1) != 2)
            throw new ArgumentException("Single qubit gate must be a 2x2 matrix.");

        // Applied in place. Each amplitude pair (i, i ^ bit) is touched exactly once, from
        // the member of the pair whose target bit is 0, so no scratch vector is needed.
        // At 24 qubits a copy would allocate 256 MB per gate.
        Complex g00 = gate[0, 0], g01 = gate[0, 1], g10 = gate[1, 0], g11 = gate[1, 1];
        int bitMask = 1 << targetQubit;

        // Below the threshold the thread pool costs more than the work itself.
        if (state.Length >= ParallelThreshold)
        {
            Parallel.For(0, state.Length, i =>
            {
                if ((i & bitMask) != 0) return;

                int flipped = i | bitMask;
                Complex a = state[i];
                Complex b = state[flipped];

                state[i] = g00 * a + g01 * b;
                state[flipped] = g10 * a + g11 * b;
            });

            return state;
        }

        for (int i = 0; i < state.Length; i++)
        {
            if ((i & bitMask) != 0) continue;

            int flipped = i | bitMask;
            Complex a = state[i];
            Complex b = state[flipped];

            state[i] = g00 * a + g01 * b;
            state[flipped] = g10 * a + g11 * b;
        }

        return state;
    }
    
    /// <summary>
    /// Extracts the 2x2 operator that a controlled gate applies to its target.
    /// </summary>
    /// <param name="gate">
    /// A controlled gate matrix, which by construction is the identity everywhere except
    /// its trailing 2x2 block. A bare 2x2 operator is returned unchanged.
    /// </param>
    /// <returns>The 2x2 operator applied when every control qubit is set.</returns>
    internal static Complex[,] ControlledCore(Complex[,] gate)
    {
        int n = gate.GetLength(0);

        return new[,]
        {
            { gate[n - 2, n - 2], gate[n - 2, n - 1] },
            { gate[n - 1, n - 2], gate[n - 1, n - 1] }
        };
    }

    /// <summary>
    /// Applies a single-qubit operator to a target qubit, but only on the basis states where
    /// every control qubit is set. Covers CNOT, CZ, CH, the controlled rotations and Toffoli.
    /// </summary>
    /// <param name="state">The current full quantum state vector, modified in place.</param>
    /// <param name="gate">The 2x2 operator to apply to the target.</param>
    /// <param name="targetQubit">The index of the target qubit.</param>
    /// <param name="controlQubits">The indices of the control qubits.</param>
    /// <returns>The updated quantum state vector.</returns>
    /// <remarks>
    /// The general <see cref="ApplyMultiQubitGate"/> path allocates a fresh state vector per
    /// gate. Controlled gates are the common case in real circuits, and they decompose into
    /// an in-place pass, so they get their own route.
    /// </remarks>
    internal static Complex[] ApplyControlledSingleQubitGate(Complex[] state, Complex[,] gate,
        int targetQubit, params int[] controlQubits)
    {
        Complex g00 = gate[0, 0], g01 = gate[0, 1], g10 = gate[1, 0], g11 = gate[1, 1];

        int targetMask = 1 << targetQubit;

        int controlMask = 0;
        foreach (int control in controlQubits)
            controlMask |= 1 << control;

        if (state.Length >= ParallelThreshold)
        {
            Parallel.For(0, state.Length, i =>
            {
                if ((i & targetMask) != 0 || (i & controlMask) != controlMask) return;

                int flipped = i | targetMask;
                Complex a = state[i];
                Complex b = state[flipped];

                state[i] = g00 * a + g01 * b;
                state[flipped] = g10 * a + g11 * b;
            });

            return state;
        }

        for (int i = 0; i < state.Length; i++)
        {
            if ((i & targetMask) != 0 || (i & controlMask) != controlMask) continue;

            int flipped = i | targetMask;
            Complex a = state[i];
            Complex b = state[flipped];

            state[i] = g00 * a + g01 * b;
            state[flipped] = g10 * a + g11 * b;
        }

        return state;
    }

    /// <summary>
    /// Applies a multi-qubit gate to a subset of qubits in a multi-qubit state vector.
    /// </summary>
    /// <param name="state">The current full quantum state vector.</param>
    /// <param name="gate">The unitary matrix representing the multi-qubit gate.</param>
    /// <param name="targetQubits">An array of qubit indices to which the gate should be applied.</param>
    /// <returns>The updated quantum state vector after applying the gate.</returns>
    public static Complex[] ApplyMultiQubitGate(Complex[] state, Complex[,] gate, int[] targetQubits)
    {
        Complex[] newState = new Complex[state.Length]; // Initialize to zeros

        int targetCount = targetQubits.Length;
        int outcomes = 1 << targetCount;

        // Precompute each target's bit mask once. The previous version called
        // Array.IndexOf inside the per-basis-state loop, turning an O(2^n * 2^k) pass into
        // O(2^n * k^2 + 2^n * 2^k).
        int[] masks = new int[targetCount];
        for (int k = 0; k < targetCount; k++)
            masks[k] = 1 << targetQubits[k];

        // Iterate through each basis state
        for (int i = 0; i < state.Length; i++)
        {
            Complex amplitude = state[i];

            if (amplitude == Complex.Zero) continue;

            // Extract the values of target qubits (as bits)
            int targetBits = 0;
            for (int k = 0; k < targetCount; k++)
            {
                if ((i & masks[k]) != 0)
                    targetBits |= 1 << k;
            }

            // Clearing the target bits once means each destination index is a plain OR.
            int baseIndex = i;
            for (int k = 0; k < targetCount; k++)
                baseIndex &= ~masks[k];

            // Apply gate operation to this basis state
            for (int j = 0; j < outcomes; j++)
            {
                Complex coefficient = gate[j, targetBits];

                if (coefficient == Complex.Zero) continue;

                // Create the new basis state index
                int newIndex = baseIndex;
                for (int k = 0; k < targetCount; k++)
                {
                    if ((j & (1 << k)) != 0)
                        newIndex |= masks[k];
                }

                newState[newIndex] += coefficient * amplitude;
            }
        }

        return newState;
    }

    /// <summary>
    /// Initializes the specified qubit to an arbitrary single-qubit state defined by amplitudes α and β.
    /// This is done by transforming the existing quantum state vector accordingly.
    /// </summary>
    /// <param name="state">The current full quantum state vector.</param>
    /// <param name="targetQubit">The index of the qubit to initialize.</param>
    /// <param name="alpha">Amplitude for the |0⟩ component of the qubit.</param>
    /// <param name="beta">Amplitude for the |1⟩ component of the qubit.</param>
    public static Complex[] InitializeState(Complex[] state, int targetQubit, Complex alpha, Complex beta)
    {
        Complex[] newState = new Complex[state.Length];

        for (int i = 0; i < state.Length; i++)
        {
            int bit = (i >> targetQubit) & 1;
            int baseIndex = i & ~(1 << targetQubit);
            
            if (bit == 0)
            {
                newState[baseIndex] += alpha * state[i];
                newState[baseIndex | (1 << targetQubit)] += beta * state[i];
            }
            else
            {
                newState[baseIndex] += beta * state[i];
                newState[baseIndex | (1 << targetQubit)] += -alpha * state[i];
            }
        }

        return newState;
    }
    
    /// <summary>
    /// Outcomes less likely than this are rounding noise and are never sampled.
    /// </summary>
    private const double NegligibleProbability = 1e-24;

    /// <summary>
    /// Reads the given qubits out of a basis state index, first listed qubit most significant.
    /// </summary>
    internal static int PackBits(int basisState, int[] qubits)
    {
        int packed = 0;

        foreach (int qubit in qubits)
            packed = (packed << 1) | ((basisState >> qubit) & 1);

        return packed;
    }

    /// <summary>
    /// Whether the qubits are the whole register, highest first, so that a packed outcome is
    /// simply the basis state index.
    /// </summary>
    private static bool IsWholeRegister(Complex[] state, int[] qubits)
    {
        if (1 << qubits.Length != state.Length) return false;

        for (int i = 0; i < qubits.Length; i++)
        {
            if (qubits[i] != qubits.Length - 1 - i) return false;
        }

        return true;
    }

    /// <summary>
    /// The running total of outcome probabilities for a measurement, ready for
    /// <see cref="SampleOutcome"/>. Reusable for any number of samples of the same state.
    /// </summary>
    /// <param name="state">The quantum state vector to measure.</param>
    /// <param name="measuredQubits">Qubits to measure; the first is the outcome's most significant bit.</param>
    /// <returns>Entry i is the total probability of outcomes 0 to i.</returns>
    internal static double[] CumulativeProbabilities(Complex[] state, int[] measuredQubits)
    {
        bool wholeRegister = IsWholeRegister(state, measuredQubits);
        double[] probabilities = new double[1 << measuredQubits.Length];

        for (int i = 0; i < state.Length; i++)
        {
            probabilities[wholeRegister ? i : PackBits(i, measuredQubits)] +=
                state[i].Real * state[i].Real + state[i].Imaginary * state[i].Imaginary;
        }

        double total = 0;

        for (int i = 0; i < probabilities.Length; i++)
        {
            if (probabilities[i] > NegligibleProbability) total += probabilities[i];
            probabilities[i] = total;
        }

        return probabilities;
    }

    /// <summary>
    /// Draws one measurement outcome.
    /// </summary>
    /// <param name="cumulative">Running totals from <see cref="CumulativeProbabilities"/>.</param>
    /// <param name="rand">Source of random numbers, can be pseudo, true random or custom.</param>
    /// <returns>The outcome, which always has a nonzero probability.</returns>
    internal static int SampleOutcome(double[] cumulative, IRandomSource rand)
    {
        double total = cumulative[cumulative.Length - 1];
        double roll = rand.NextDouble() * total;

        // Binary search for the first outcome whose running total exceeds the roll. An
        // impossible outcome repeats the previous total, so it can never be first. Reaching
        // the total also counts, so a source that returns 1.0 gets the last possible outcome.
        int low = 0, high = cumulative.Length - 1;

        while (low < high)
        {
            int middle = low + (high - low) / 2;

            if (cumulative[middle] > roll || cumulative[middle] >= total) high = middle;
            else low = middle + 1;
        }

        return low;
    }

    /// <summary>
    /// Collapses the state to a measured outcome.
    /// </summary>
    internal static Complex[] Collapse(Complex[] state, int[] measuredQubits, int outcome) =>
        IsWholeRegister(state, measuredQubits)
            ? CollapseToState(state, outcome)
            : CollapseToPartialMeasurement(state, measuredQubits, outcome);

    /// <summary>
    /// Collapses the quantum state to a single basis state based on the measured result.
    /// After measurement, all states except the measured state are set to zero, and the measured state is set to 1.
    /// </summary>
    /// <param name="state">The quantum state vector before measurement.</param>
    /// <param name="result">The index of the measured basis state.</param>
    /// <returns>The collapsed quantum state vector with all other states set to 0, except for the measured state.</returns>
    internal static Complex[] CollapseToState(Complex[] state, int result)
    {
        // Create a new state vector, initially filled with 0
        Complex[] collapsedState = new Complex[state.Length];

        // Set the component of the measured state to 1 (collapse to the measured state)
        collapsedState[result] = Complex.One;
        
        return collapsedState;
    }
    
    /// <summary>
    /// Collapses the quantum state vector based on the result of a partial measurement.
    /// Only the amplitudes consistent with the measured result on the specified qubits are preserved;
    /// all other amplitudes are set to zero. The remaining state is renormalized to maintain a valid quantum state.
    /// </summary>
    /// <param name="state">The quantum state vector before measurement.</param>
    /// <param name="measuredQubits">Indices of the qubits that were measured.</param>
    /// <param name="result">
    /// The integer-encoded result of the measurement, where the bit order corresponds to the order of qubit indices in <paramref name="measuredQubits"/>.
    /// </param>
    /// <returns>The collapsed and normalized quantum state vector after partial measurement.</returns>
    internal static Complex[] CollapseToPartialMeasurement(Complex[] state, int[] measuredQubits, int result)
    {
        Complex[] collapsed = new Complex[state.Length];
        double normSquared = 0.0;

        for (int i = 0; i < state.Length; i++)
        {
            if (PackBits(i, measuredQubits) == result)
            {
                collapsed[i] = state[i];
                normSquared += state[i].Magnitude * state[i].Magnitude;
            }
            else
            {
                collapsed[i] = Complex.Zero;
            }
        }
        
        double norm = System.Math.Sqrt(normSquared);
        for (int i = 0; i < collapsed.Length; i++)
        {
            collapsed[i] /= norm;
        }

        return collapsed;
    }
    
    /// <summary>
    /// The squared singular values of a matrix, in no particular order.
    /// </summary>
    /// <param name="rows">The matrix, one array per row. Overwritten.</param>
    /// <remarks>
    /// One-sided Jacobi: rotates pairs of rows until all are orthogonal, at which point the
    /// squared row lengths are the answer.
    /// </remarks>
    internal static double[] SquaredSingularValues(Complex[][] rows)
    {
        const double orthogonal = 1e-14;
        const int maxSweeps = 60;   // convergence is quadratic; about ten is typical

        bool rotated = true;

        for (int sweep = 0; rotated && sweep < maxSweeps; sweep++)
        {
            rotated = false;

            for (int p = 0; p < rows.Length; p++)
            for (int q = p + 1; q < rows.Length; q++)
            {
                Complex[] a = rows[p], b = rows[q];
                Complex overlap = Complex.Zero;

                for (int k = 0; k < a.Length; k++)
                    overlap += Complex.Conjugate(a[k]) * b[k];

                double size = overlap.Magnitude;

                if (size <= orthogonal) continue;

                rotated = true;

                double zeta = (SquaredLength(b) - SquaredLength(a)) / (2 * size);
                double tan = (zeta < 0 ? -1 : 1) / (System.Math.Abs(zeta) + System.Math.Sqrt(1 + zeta * zeta));
                double cos = 1 / System.Math.Sqrt(1 + tan * tan);
                double sin = cos * tan;
                Complex unphase = Complex.Conjugate(overlap) / size;

                for (int k = 0; k < a.Length; k++)
                {
                    Complex x = a[k], y = unphase * b[k];

                    a[k] = cos * x - sin * y;
                    b[k] = sin * x + cos * y;
                }
            }
        }

        return rows.Select(SquaredLength).ToArray();
    }

    private static double SquaredLength(Complex[] vector)
    {
        double sum = 0;

        foreach (Complex c in vector)
            sum += c.Real * c.Real + c.Imaginary * c.Imaginary;

        return sum;
    }

    /// <summary>
    /// Determines whether a given complex matrix is unitary.
    /// </summary>
    /// <param name="matrix">
    /// A matrix of complex numbers to be tested for unitarity.
    /// </param>
    /// <returns>
    /// <c>true</c> if the matrix is unitary (i.e., its conjugate transpose is its inverse); otherwise, <c>false</c>.
    /// </returns>
    internal static bool IsUnitary(Complex[,] matrix)
    {
        int rows = matrix.GetLength(0);
        int cols = matrix.GetLength(1);

        // Matrix must be square
        if (rows != cols)
            return false;

        // Step 1: Calculate the conjugate transpose (A†) of the matrix
        Complex[,] conjugateTranspose = Adjoint(matrix);

        // Step 2: Multiply the matrix by its conjugate transpose (A * A†)
        Complex[,] result = new Complex[rows, cols];
        for (int i = 0; i < rows; i++)
        {
            for (int j = 0; j < cols; j++)
            {
                Complex sum = Complex.Zero;
                for (int k = 0; k < rows; k++)
                {
                    sum += matrix[i, k] * conjugateTranspose[k, j];
                }
                result[i, j] = sum;
            }
        }

        // Step 3: Check if the result is the identity matrix.
        // Compared with a tolerance, not for exact equality: gates built from 1/sqrt(2)
        // (Hadamard, CH, SX...) produce 1.0000000000000002 on the diagonal.
        for (int i = 0; i < rows; i++)
        {
            for (int j = 0; j < cols; j++)
            {
                Complex expected = i == j ? Complex.One : Complex.Zero;

                if (!(Complex.Abs(result[i, j] - expected) <= Tolerance)) // written so that NaN fails
                    return false;
            }
        }

        return true;
    }
}