#if TRUEBIM_SLAB_LEGACY
namespace TrueBIM.App.Modules.SlabReinforcement;

internal static class SlabLegacyRows
{
    // Split the exact stations into disjoint regions. A legacy area needs two
    // boundary rows. Never borrow a row from the next region or duplicate it.
    internal static IEnumerable<double[]> Runs(IReadOnlyList<double> rows, double tolerance)
    {
        for (int first = 0; first < rows.Count;)
        {
            if (first + 1 == rows.Count)
                throw new InvalidOperationException("Revit 2019–2021 не позволяет задать одиночный крайний ряд. Измените шаг.");
            double pitch = rows[first + 1] - rows[first];
            int next = first + 2;
            while (next < rows.Count &&
                   Math.Abs(rows[next] - rows[first] - (next - first) * pitch) <= tolerance)
                next++;
            if (next == rows.Count - 1 && next - first > 2)
                next--;
            yield return rows.Skip(first).Take(next - first).ToArray();
            first = next;
        }
    }
}
#endif
