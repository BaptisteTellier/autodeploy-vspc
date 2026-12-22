namespace AutodeployVspc.Service.Api;

/// <summary>
/// Responses in the shape the VSPC UI transport expects:
/// <c>{ "data": ... }</c> on success, <c>{ "errors": [ { "message": ... } ] }</c> on failure.
/// </summary>
public static class Envelope
{
    public static IResult Data<T>(T data, int? total = null) => Results.Json(
        total is null
            ? new { data }
            : (object)new { data, meta = new { pagingInfo = new { total, count = total, offset = 0 } } });

    public static IResult Error(int status, string message) =>
        Results.Json(new { errors = new[] { new { message, code = status } } }, statusCode: status);
}
