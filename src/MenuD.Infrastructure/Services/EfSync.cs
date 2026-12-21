using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

internal static class EfSync
{
    /// <summary>Deixa a lista filha (já carregada) igual à desejada: remove, atualiza e cria pelo Id.</summary>
    public static void SyncChildren<T>(AppDbContext db, List<T> current, List<T> desired, Func<T, Guid> key,
        Action<T, T> copy, Func<T, T> create) where T : class
    {
        var desiredIds = desired.Select(key).ToHashSet();
        foreach (var removed in current.Where(c => !desiredIds.Contains(key(c))).ToList())
        {
            current.Remove(removed);
            db.Remove(removed);
        }
        foreach (var source in desired)
        {
            var target = current.FirstOrDefault(c => key(c) == key(source));
            if (target is null)
            {
                target = create(source);
                current.Add(target);
                db.Add(target);
            }
            copy(target, source);
        }
    }
}
