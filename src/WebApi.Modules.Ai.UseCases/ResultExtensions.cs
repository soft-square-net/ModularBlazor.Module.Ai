namespace soft.square.net.WebApi.Modules.Ai.UseCases;

public static class ResultExtensions
{
    /// <summary>A failed <see cref="Result"/> as a <see cref="Result{T}"/>: same status, same messages.</summary>
    public static Result<T> As<T>(this Result failure) =>
        Convert<T>(failure.Status, failure.Errors, failure.ValidationErrors);

    /// <summary>A failed <see cref="Result{TIn}"/> as a <see cref="Result{TOut}"/>: same status, same messages.</summary>
    public static Result<TOut> FailAs<TIn, TOut>(this Result<TIn> failure) =>
        Convert<TOut>(failure.Status, failure.Errors, failure.ValidationErrors);

    private static Result<T> Convert<T>(ResultStatus status, IEnumerable<string> errors, IEnumerable<ValidationError> validation) => status switch
    {
        ResultStatus.Forbidden => Result<T>.Forbidden([.. errors]),
        ResultStatus.NotFound => Result<T>.NotFound([.. errors]),
        ResultStatus.Conflict => Result<T>.Conflict([.. errors]),
        ResultStatus.Unauthorized => Result<T>.Unauthorized([.. errors]),
        ResultStatus.Unavailable => Result<T>.Unavailable([.. errors]),
        ResultStatus.Invalid => Result<T>.Invalid([.. validation]),
        ResultStatus.Ok => throw new InvalidOperationException("Only a failed result converts."),
        _ => Result<T>.Error(new ErrorList([.. errors]))
    };
}
