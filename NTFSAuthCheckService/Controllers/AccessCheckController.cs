using Microsoft.AspNetCore.Mvc;
using NTFSAuthCheckService.Models;
using NTFSAuthCheckService.Services;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace NTFSAuthCheckService.Controllers;

/// <summary>NTFS 读取权限查询接口。</summary>
[ApiController]
[Route("api/access")]
public sealed class AccessCheckController : ControllerBase {
    private readonly AccessCheckService _service;
    private readonly ILogger<AccessCheckController> _logger;

    public AccessCheckController(AccessCheckService service, ILogger<AccessCheckController> logger) {
        _service = service;
        _logger = logger;
    }

    /// <summary>判断某用户对某绝对路径是否具有读取权限（文件=读内容，目录=列目录）。</summary>
    [HttpPost("check")]
    [ProducesResponseType<ApiResponse<AccessCheckResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiResponse<AccessCheckResponse>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiResponse<AccessCheckResponse>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiResponse<AccessCheckResponse>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiResponse<AccessCheckResponse>>(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType<ApiResponse<AccessCheckResponse>>(StatusCodes.Status503ServiceUnavailable)]
    public ActionResult<ApiResponse<AccessCheckResponse>> Check([FromBody] AccessCheckRequest? request) {
        if (request is null) {
            return BadRequest(ApiResponse<AccessCheckResponse>.Fail(
                StatusCodes.Status400BadRequest, "请求体不能为空"));
        }

        if (string.IsNullOrWhiteSpace(request.Path)) {
            ModelState.AddModelError(nameof(request.Path), "path 不能为空");
        }

        if (string.IsNullOrWhiteSpace(request.User)) {
            ModelState.AddModelError(nameof(request.User), "user 不能为空");
        }

        if (!ModelState.IsValid) {
            return BadRequest(ApiResponse<AccessCheckResponse>.FromModelState(ModelState));
        }

        long started = Stopwatch.GetTimestamp();

        ObjectResult Fail(int statusCode, string message) {
            _logger.LogWarning(
                "access check failed path={Path} user={User} status={Status} detail={Detail}",
                request.Path, request.User, statusCode, message);

            return new ObjectResult(ApiResponse<AccessCheckResponse>.Fail(statusCode, message)) {
                StatusCode = statusCode,
            };
        }

        try {
            AccessCheckResponse response = _service.Check(request.Path, request.User);

            _logger.LogInformation(
                "access check path={Path} user={User} sid={Sid} allowed={Allowed} elapsedMs={ElapsedMs}",
                response.Path, response.User, response.Sid, response.Allowed,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds);

            return Ok(ApiResponse<AccessCheckResponse>.Ok(response));
        }
        // 注意 catch 顺序：FileNotFoundException/DirectoryNotFoundException 派生自 IOException，
        // 必须排在它前面，否则 404 会被 400 吞掉。
        catch (IdentityNotMappedException ex) {
            return Fail(StatusCodes.Status400BadRequest, ex.Message);
        } catch (ArgumentException ex) {
            return Fail(StatusCodes.Status400BadRequest, ex.Message);
        } catch (UnauthorizedAccessException ex) {
            return Fail(StatusCodes.Status403Forbidden, ex.Message);
        } catch (FileNotFoundException ex) {
            return Fail(StatusCodes.Status404NotFound, ex.Message);
        } catch (DirectoryNotFoundException ex) {
            return Fail(StatusCodes.Status404NotFound, ex.Message);
        } catch (IOException ex) {
            return Fail(StatusCodes.Status400BadRequest, ex.Message);
        } catch (UserContextUnavailableException ex) {
            return Fail(StatusCodes.Status503ServiceUnavailable, ex.Message);
        } catch (Win32Exception ex) {
            return Fail(StatusCodes.Status500InternalServerError, ex.Message);
        }
    }
}