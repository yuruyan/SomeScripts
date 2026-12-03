using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using NTFSAuthCheckService.Authz;
using NTFSAuthCheckService.Models;
using NTFSAuthCheckService.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
// [ApiController] 的自动 400（如请求体无法解析、类型不匹配）也必须返回统一信封。
builder.Services.Configure<ApiBehaviorOptions>(options => {
    options.InvalidModelStateResponseFactory = context =>
        new BadRequestObjectResult(ApiResponse<object>.FromModelState(context.ModelState));
});
builder.Services.AddOptions<AccessCheckOptions>()
    .Bind(builder.Configuration.GetSection(AccessCheckOptions.SectionName))
    .Validate(o => o.ClientContextTtlMinutes >= 1, "AccessCheck:ClientContextTtlMinutes 必须 >= 1")
    .ValidateOnStart();
builder.Services.AddSingleton<AuthzSession>();
builder.Services.AddSingleton<ClientContextCache>();
builder.Services.AddSingleton<AccessCheckService>();

var app = builder.Build();

// 启动即初始化 Authz 资源管理器：配置或权限问题立刻暴露，而不是等第一个请求。
app.Services.GetRequiredService<AuthzSession>();

// 未处理异常同样走统一信封；异常细节只进日志，不外泄。
app.UseExceptionHandler(branch => branch.Run(async context => {
    IExceptionHandlerFeature? feature = context.Features.Get<IExceptionHandlerFeature>();
    context.RequestServices.GetRequiredService<ILogger<Program>>()
        .LogError(feature?.Error, "未处理的异常 path={Path}", context.Request.Path);

    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await context.Response.WriteAsJsonAsync(
        ApiResponse<object>.Fail(StatusCodes.Status500InternalServerError, "服务内部错误"));
}));

app.MapControllers();

app.Run();
