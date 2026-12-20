var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient("proxy", client => client.Timeout = TimeSpan.FromSeconds(10));
var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapMethods("/{**path}", new[] { "GET", "POST" }, async (HttpContext context, IHttpClientFactory clients) =>
{
    string path = context.Request.Path.Value ?? "";
    string? service = null;

    if (path.StartsWith("/accounts", StringComparison.OrdinalIgnoreCase))
        service = Environment.GetEnvironmentVariable("PAYMENTS_URL") ?? "http://payments:8080";
    else if (path.StartsWith("/orders", StringComparison.OrdinalIgnoreCase))
        service = Environment.GetEnvironmentVariable("ORDERS_URL") ?? "http://orders:8080";

    if (service == null)
    {
        context.Response.StatusCode = 404;
        await context.Response.WriteAsJsonAsync(new { error = "Маршрут не найден" });
        return;
    }

    try
    {
        using var request = new HttpRequestMessage(
            new HttpMethod(context.Request.Method),
            service + context.Request.Path + context.Request.QueryString);

        if (context.Request.Method == "POST")
        {
            request.Content = new StreamContent(context.Request.Body);
            if (context.Request.ContentType != null)
                request.Content.Headers.TryAddWithoutValidation("Content-Type", context.Request.ContentType);
        }

        using var response = await clients.CreateClient("proxy").SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);

        context.Response.StatusCode = (int)response.StatusCode;
        if (response.Content.Headers.ContentType != null)
            context.Response.ContentType = response.Content.Headers.ContentType.ToString();

        await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
    }
    catch (TaskCanceledException) when (!context.RequestAborted.IsCancellationRequested)
    {
        context.Response.StatusCode = 504;
        await context.Response.WriteAsJsonAsync(new { error = "Сервис не ответил вовремя" });
    }
    catch (HttpRequestException)
    {
        context.Response.StatusCode = 503;
        await context.Response.WriteAsJsonAsync(new { error = "Сервис временно недоступен" });
    }
});

app.Run();
