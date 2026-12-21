namespace SeuMenu.Infrastructure.Services;

public record Result<T>(T? Value, IReadOnlyList<string> Errors)
{
    public bool Succeeded => Errors.Count == 0;
    public static Result<T> Ok(T value) => new(value, []);
    public static Result<T> Fail(IEnumerable<string> errors) => new(default, errors.ToList());
    public static Result<T> Fail(string error) => new(default, [error]);
}
