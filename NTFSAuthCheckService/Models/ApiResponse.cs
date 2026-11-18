using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.Text.Json.Serialization;

namespace NTFSAuthCheckService.Models;

/// <summary>
/// 统一响应信封：所有接口（成功、业务失败、参数校验失败、未处理异常）都返回该结构。
/// HTTP 状态码保持语义（200/400/403/404/500/503），<see cref="Code"/> 与之一致。
/// </summary>
/// <param name="Success">请求是否成功完成（<c>allowed=false</c> 仍算成功，表示判定结果）。</param>
/// <param name="Code">HTTP 状态码。</param>
/// <param name="Message">失败的人类可读说明；成功时为 null（不序列化）。</param>
/// <param name="Data">业务数据；失败时为 null。</param>
/// <param name="Errors">参数校验失败的字段错误；非校验失败时为 null（不序列化）。</param>
public sealed record ApiResponse<T>(
    bool Success,
    int Code,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message,
    T? Data,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, string[]>? Errors = null) {
    public const string ValidationFailedMessage = "请求参数校验失败";

    public static ApiResponse<T> Ok(T data) => new(true, StatusCodes.Status200OK, null, data);

    public static ApiResponse<T> Fail(
        int code,
        string message,
        IReadOnlyDictionary<string, string[]>? errors = null) => new(false, code, message, default, errors);

    /// <summary>把 ModelState 转成信封；供控制器与 <c>InvalidModelStateResponseFactory</c> 共用。</summary>
    public static ApiResponse<T> FromModelState(ModelStateDictionary modelState) {
        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);

        foreach ((string key, ModelStateEntry entry) in modelState) {
            if (entry.Errors.Count == 0) {
                continue;
            }

            errors[key] = entry.Errors
                .Select(error => string.IsNullOrEmpty(error.ErrorMessage)
                    ? error.Exception?.Message ?? "参数无效"
                    : error.ErrorMessage)
                .ToArray();
        }

        return Fail(StatusCodes.Status400BadRequest, ValidationFailedMessage, errors);
    }
}