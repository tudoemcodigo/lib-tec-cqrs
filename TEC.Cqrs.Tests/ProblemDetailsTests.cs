using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using TEC.Core.Common.Results;
using TEC.Core.Exceptions;
using TEC.Core.Responses.Pagination;
using TEC.Cqrs.AspNetCore;
using TEC.Cqrs.AspNetCore.Internal;
using TUnit.Assertions.Enums;

namespace TEC.Cqrs.Tests;

/// <summary>Formato padrão: sucesso com o valor direto e falha em <c>application/problem+json</c> (RFC 9457).</summary>
public class ProblemDetailsTests
{
    private sealed record ClienteDto(Guid Id, string Nome);

    private sealed record Response(HttpContext Context, string Raw)
    {
        public JsonElement Json => JsonDocument.Parse(Raw).RootElement;

        public string[] PropertyNames => [.. Json.EnumerateObject().Select(p => p.Name)];
    }

    private static async Task<Response> ExecuteAsync(IResult result, string path = "/clientes/42", string query = "",
        IServiceProvider? services = null, string traceId = "trace-123")
    {
        // O TUnit executa cada teste dentro de uma Activity; sem limpar, o traceId viria dela e não do TraceIdentifier
        Activity.Current = null;
        var context = new DefaultHttpContext { TraceIdentifier = traceId, RequestServices = services ?? HttpFormats.ProblemDetails };
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query);
        context.Response.Body = new MemoryStream();

        await result.ExecuteAsync(context);

        context.Response.Body.Position = 0;
        return new Response(context, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    // ---------- sucesso ----------

    [Test]
    public async Task Success_with_value_returns_200_and_the_raw_value()
    {
        var id = Guid.NewGuid();

        var response = await ExecuteAsync(Result.Success(new ClienteDto(id, "Maria")).ToHttpResult());

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Context.Response.ContentType).IsEqualTo("application/json; charset=utf-8");
        await Assert.That(response.Raw).IsEqualTo($$"""{"id":"{{id}}","nome":"Maria"}""");
    }

    [Test]
    public async Task Success_without_value_returns_204_without_body()
    {
        var response = await ExecuteAsync(Result.Success().ToHttpResult());
        var noContent = await ExecuteAsync(Result.Success().ToNoContentHttpResult());

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(204);
        await Assert.That(response.Raw).IsEqualTo("");
        await Assert.That(noContent.Context.Response.StatusCode).IsEqualTo(204);
        await Assert.That(noContent.Raw).IsEqualTo("");
        await Assert.That(Result.Success().ToHttpResult().StatusCode).IsNull(); // depende do formato, só conhecido na execução
        await Assert.That(Result.Success().ToNoContentHttpResult().StatusCode).IsEqualTo(204);
    }

    [Test]
    public async Task Created_returns_201_with_location_and_the_raw_value()
    {
        var id = Guid.NewGuid();

        var response = await ExecuteAsync(Result.Success(new ClienteDto(id, "Ana")).ToCreatedHttpResult(c => $"/clientes/{c.Id}"));

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(201);
        await Assert.That(response.Context.Response.Headers.Location.ToString()).IsEqualTo($"/clientes/{id}");
        await Assert.That(response.Json.GetProperty("nome").GetString()).IsEqualTo("Ana");
        await Assert.That(response.Json.TryGetProperty("success", out _)).IsFalse();
    }

    [Test]
    public async Task Paged_success_returns_items_and_pagination_without_envelope_fields()
    {
        Result<PagedResult<string>> result = new PagedResult<string>(["Ana", "Bia"], 1, 2, 5);

        var response = await ExecuteAsync(result.ToHttpResult());

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(200);
        await Assert.That(response.PropertyNames).IsEquivalentTo(new[] { "items", "pagination" }, CollectionOrdering.Matching);
        await Assert.That(response.Json.GetProperty("items").GetArrayLength()).IsEqualTo(2);
        await Assert.That(response.Json.GetProperty("pagination").GetProperty("totalPages").GetInt32()).IsEqualTo(3);
        await Assert.That(response.Json.GetProperty("pagination").GetProperty("hasNextPage").GetBoolean()).IsTrue();
    }

    [Test]
    public async Task Inconsistent_paged_result_is_rejected_when_created()
    {
        Result<PagedResult<string>> result = new PagedResult<string>(["a", "b", "c"], 1, 2, 10);

        await Assert.That(() => result.ToHttpResult()).Throws<ArgumentException>();
    }

    // ---------- falha: formato exato ----------

    [Test]
    public async Task NotFound_has_exactly_the_documented_shape()
    {
        var result = Result.Failure<ClienteDto>(Error.NotFound("CLIENTE_NAO_ENCONTRADO", "Cliente não encontrado."));

        var response = await ExecuteAsync(result.ToHttpResult(), path: "/clientes/42", query: "?token=segredo&x=1");

        await Assert.That(response.Raw).IsEqualTo(
            """{"type":"urn:tec:problema:cliente-nao-encontrado","title":"Recurso não encontrado","status":404,"detail":"Cliente não encontrado.","instance":"/clientes/42","codigo":"CLIENTE_NAO_ENCONTRADO","erros":[{"codigo":"CLIENTE_NAO_ENCONTRADO","mensagem":"Cliente não encontrado."}],"traceId":"trace-123"}""");
        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(404);
        await Assert.That(response.Context.Response.ContentType).IsEqualTo("application/problem+json");
    }

    [Test]
    public async Task Validation_errors_list_every_field_and_detail_is_the_first_message()
    {
        var result = Result.Failure(
            Error.Validation("NOME_OBRIGATORIO", "Nome é obrigatório.", "nome"),
            Error.Validation("CPF_INVALIDO", "CPF inválido.", "cpf"));

        var response = await ExecuteAsync(result.ToHttpResult());
        var json = response.Json;

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(400);
        await Assert.That(json.GetProperty("title").GetString()).IsEqualTo("Requisição inválida");
        await Assert.That(json.GetProperty("detail").GetString()).IsEqualTo("Nome é obrigatório.");
        await Assert.That(json.GetProperty("codigo").GetString()).IsEqualTo("NOME_OBRIGATORIO");
        await Assert.That(json.GetProperty("erros").GetArrayLength()).IsEqualTo(2);
        await Assert.That(json.GetProperty("erros")[1].GetProperty("campo").GetString()).IsEqualTo("cpf");
        await Assert.That(json.GetProperty("erros")[0].EnumerateObject().Select(p => p.Name))
            .IsEquivalentTo(new[] { "codigo", "mensagem", "campo" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task Error_without_field_omits_campo_and_null_properties()
    {
        var response = await ExecuteAsync(Result.Failure(Error.Conflict("X_DUPLICADO", "Já existe.")).ToHttpResult());

        await Assert.That(response.Json.GetProperty("erros")[0].TryGetProperty("campo", out _)).IsFalse();
        await Assert.That(response.Raw).DoesNotContain("null");
    }

    [Test]
    [Arguments(ErrorType.Validation, 400, "Requisição inválida")]
    [Arguments(ErrorType.Unauthorized, 401, "Não autenticado")]
    [Arguments(ErrorType.Forbidden, 403, "Acesso negado")]
    [Arguments(ErrorType.NotFound, 404, "Recurso não encontrado")]
    [Arguments(ErrorType.Conflict, 409, "Conflito")]
    [Arguments(ErrorType.BusinessRule, 422, "Regra de negócio violada")]
    [Arguments(ErrorType.TooManyRequests, 429, "Muitas requisições")]
    public async Task Each_error_type_maps_to_its_status_and_fixed_title(ErrorType type, int status, string title)
    {
        var error = new Error("MEU_CODIGO", "Mensagem específica da requisição.", type);

        var response = await ExecuteAsync(Result.Failure<int>(error).ToHttpResult());

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(status);
        await Assert.That(response.Json.GetProperty("status").GetInt32()).IsEqualTo(status);
        await Assert.That(response.Json.GetProperty("title").GetString()).IsEqualTo(title);
        await Assert.That(response.Json.GetProperty("type").GetString()).IsEqualTo("urn:tec:problema:meu-codigo");
        await Assert.That(response.Json.GetProperty("detail").GetString()).IsEqualTo("Mensagem específica da requisição.");
        await Assert.That(response.Context.Response.ContentType).IsEqualTo("application/problem+json");
    }

    [Test]
    [Arguments(ErrorType.Failure, 500, "Erro interno")]
    [Arguments(ErrorType.ExternalService, 502, "Serviço externo indisponível")]
    public async Task Internal_failures_expose_only_the_generic_problem(ErrorType type, int status, string title)
    {
        var error = new Error("DB_TIMEOUT", "Timeout em sql-prod-01 senha=abc", type);

        var response = await ExecuteAsync(Result.Failure<int>(error).ToHttpResult());

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(status);
        await Assert.That(response.Raw).IsEqualTo(
            $$"""{"type":"about:blank","title":"{{title}}","status":{{status}},"instance":"/clientes/42","traceId":"trace-123"}""");
        await Assert.That(response.Raw).DoesNotContain("sql-prod-01");
        await Assert.That(response.Raw).DoesNotContain("DB_TIMEOUT");
        await Assert.That(response.Context.Response.ContentType).IsEqualTo("application/problem+json");
    }

    [Test]
    public async Task Internal_error_in_any_position_hides_every_other_error()
    {
        var result = Result.Failure(
            Error.Validation("NOME_OBRIGATORIO", "Nome é obrigatório.", "nome"),
            Error.ExternalService("GATEWAY", "gateway-interno:8443 recusou"));

        var response = await ExecuteAsync(result.ToNoContentHttpResult());

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(502);
        await Assert.That(response.PropertyNames).IsEquivalentTo(new[] { "type", "title", "status", "instance", "traceId" }, CollectionOrdering.Matching);
        await Assert.That(response.Raw).DoesNotContain("gateway-interno");
        await Assert.That(response.Raw).DoesNotContain("NOME_OBRIGATORIO");
    }

    [Test]
    public async Task Paged_failure_has_the_same_problem_shape()
    {
        var response = await ExecuteAsync(Result.Failure<PagedResult<string>>(Error.NotFound("LISTA_VAZIA", "Nada.")).ToHttpResult());

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(404);
        await Assert.That(response.Json.GetProperty("codigo").GetString()).IsEqualTo("LISTA_VAZIA");
        await Assert.That(response.Json.TryGetProperty("items", out _)).IsFalse();
    }

    [Test]
    public async Task Failed_created_has_no_location()
    {
        var response = await ExecuteAsync(Result.Failure<int>(Error.Conflict("X", "x")).ToCreatedHttpResult(_ => "/x/1"));

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(409);
        await Assert.That(response.Context.Response.Headers.ContainsKey("Location")).IsFalse();
    }

    // ---------- instance e traceId ----------

    [Test]
    public async Task Instance_is_the_request_path_without_query_string()
    {
        var response = await ExecuteAsync(Result.Failure(Error.NotFound("X", "x")).ToHttpResult(),
            path: "/pedidos/7/itens", query: "?cpf=12345678909&token=abc");

        await Assert.That(response.Json.GetProperty("instance").GetString()).IsEqualTo("/pedidos/7/itens");
        await Assert.That(response.Raw).DoesNotContain("12345678909");
        await Assert.That(response.Raw).DoesNotContain("token");
    }

    [Test]
    public async Task Instance_includes_path_base_and_falls_back_to_root()
    {
        Activity.Current = null;
        var context = new DefaultHttpContext { RequestServices = HttpFormats.ProblemDetails };
        context.Request.PathBase = "/api";
        context.Request.Path = "/clientes";
        context.Response.Body = new MemoryStream();
        await Result.Failure(Error.NotFound("X", "x")).ToHttpResult().ExecuteAsync(context);
        context.Response.Body.Position = 0;
        var withBase = JsonDocument.Parse(await new StreamReader(context.Response.Body).ReadToEndAsync()).RootElement;

        var root = await ExecuteAsync(Result.Failure(Error.NotFound("X", "x")).ToHttpResult(), path: "");

        await Assert.That(withBase.GetProperty("instance").GetString()).IsEqualTo("/api/clientes");
        await Assert.That(root.Json.GetProperty("instance").GetString()).IsEqualTo("/");
    }

    [Test]
    public async Task TraceId_comes_from_the_current_Activity_or_the_TraceIdentifier()
    {
        var withoutActivity = await ExecuteAsync(Result.Failure(Error.NotFound("X", "x")).ToHttpResult());

        using var activity = new Activity("teste").Start();
        var context = new DefaultHttpContext { TraceIdentifier = "outro", RequestServices = HttpFormats.ProblemDetails };
        context.Response.Body = new MemoryStream();
        await Result.Failure(Error.NotFound("X", "x")).ToHttpResult().ExecuteAsync(context);
        context.Response.Body.Position = 0;
        var withActivity = JsonDocument.Parse(await new StreamReader(context.Response.Body).ReadToEndAsync()).RootElement;

        await Assert.That(withoutActivity.Json.GetProperty("traceId").GetString()).IsEqualTo("trace-123");
        await Assert.That(withActivity.GetProperty("traceId").GetString()).IsEqualTo(activity.TraceId.ToString());
    }

    // ---------- código -> type ----------

    [Test]
    [Arguments("CLIENTE_NAO_ENCONTRADO", "urn:tec:problema:cliente-nao-encontrado")]
    [Arguments("cpf-invalido", "urn:tec:problema:cpf-invalido")]
    [Arguments("IDEMPOTENCY KEY.INVALIDA", "urn:tec:problema:idempotency-key-invalida")]
    [Arguments("__A__B__", "urn:tec:problema:a-b")]
    [Arguments("Ação_Inválida", "urn:tec:problema:acao-invalida")]
    [Arguments("CONFIGURAÇÃO_NÃO_ENCONTRADA", "urn:tec:problema:configuracao-nao-encontrada")]
    [Arguments("Coração", "urn:tec:problema:coracao")]
    [Arguments("ÀÉÎÕÜ_çÇ", "urn:tec:problema:aeiou-cc")]
    [Arguments("ação", "urn:tec:problema:acao")]
    [Arguments("!@#$%", "about:blank")]
    [Arguments("😀 ✓ §", "about:blank")]
    [Arguments("\u0301\u0327", "about:blank")] // só marcas de combinação (U+0301 e U+0327)
    [Arguments("PEDIDO#7/../x", "urn:tec:problema:pedido-7-x")]
    [Arguments("___", "about:blank")]
    [Arguments("", "about:blank")]
    [Arguments(null, "about:blank")]
    public async Task Code_becomes_a_lowercase_hyphenated_urn(string? code, string expected) =>
        await Assert.That(ProblemFactory.TypeUri(code)).IsEqualTo(expected);

    // ---------- exception handler ----------

    private static async Task<Response> HandleAsync(Exception exception, HttpErrorFormat format = HttpErrorFormat.ProblemDetails,
        string path = "/clientes/1", string query = "?x=1")
    {
        Activity.Current = null;
        using var provider = TestHost.Build(errorFormat: format);
        var context = new DefaultHttpContext { RequestServices = provider, TraceIdentifier = "trace-123" };
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query);
        context.Response.Body = new MemoryStream();
        context.Features.Set<IExceptionHandlerFeature>(new ExceptionHandlerFeature { Error = exception, Path = path });

        await ApplicationBuilderExtensions.HandleExceptionAsync(context);

        context.Response.Body.Position = 0;
        return new Response(context, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    [Test]
    public async Task Exception_handler_unknown_exception_is_a_generic_500_problem()
    {
        var response = await HandleAsync(new InvalidOperationException("connection string secreta em srv-db-01\n   at Foo.Bar()"));

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(500);
        await Assert.That(response.Context.Response.ContentType).IsEqualTo("application/problem+json");
        await Assert.That(response.Raw).IsEqualTo(
            """{"type":"about:blank","title":"Erro interno","status":500,"instance":"/clientes/1","traceId":"trace-123"}""");
    }

    [Test]
    public async Task Exception_handler_AppException_uses_its_status_and_errors()
    {
        var response = await HandleAsync(new NotFoundException("CLIENTE_NAO_ENCONTRADO", "Cliente não encontrado."));

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(404);
        await Assert.That(response.Json.GetProperty("type").GetString()).IsEqualTo("urn:tec:problema:cliente-nao-encontrado");
        await Assert.That(response.Json.GetProperty("detail").GetString()).IsEqualTo("Cliente não encontrado.");
    }

    [Test]
    public async Task Exception_handler_integration_failure_is_a_generic_502_problem()
    {
        var response = await HandleAsync(new IntegrationException("Pagamentos", "token=xyz no gateway"));

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(502);
        await Assert.That(response.Raw).DoesNotContain("xyz");
        await Assert.That(response.Raw).DoesNotContain("detail");
        await Assert.That(response.Raw).DoesNotContain("erros");
    }

    [Test]
    public async Task Exception_handler_bad_request_has_blank_type_and_no_exception_text()
    {
        var response = await HandleAsync(new BadHttpRequestException("Failed to read parameter \"SenhaInterna\"", 413));

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(413);
        await Assert.That(response.Json.GetProperty("type").GetString()).IsEqualTo("about:blank");
        await Assert.That(response.Json.GetProperty("title").GetString()).IsEqualTo("Corpo da requisição grande demais");
        await Assert.That(response.Json.GetProperty("detail").GetString()).IsEqualTo("O corpo da requisição excede o tamanho máximo permitido.");
        await Assert.That(response.Json.TryGetProperty("codigo", out _)).IsFalse();
        await Assert.That(response.Json.TryGetProperty("erros", out _)).IsFalse();
        await Assert.That(response.Raw).DoesNotContain("SenhaInterna");
    }

    [Test]
    public async Task Exception_handler_follows_the_configured_format()
    {
        var problem = await HandleAsync(new NotFoundException("X", "x"));
        var envelope = await HandleAsync(new NotFoundException("X", "x"), HttpErrorFormat.ApiResponse);

        await Assert.That(problem.Context.Response.ContentType).IsEqualTo("application/problem+json");
        await Assert.That(problem.Json.TryGetProperty("success", out _)).IsFalse();
        await Assert.That(envelope.Context.Response.ContentType).IsEqualTo("application/json; charset=utf-8");
        await Assert.That(envelope.Json.GetProperty("success").GetBoolean()).IsFalse();
        await Assert.That(envelope.Json.GetProperty("traceId").GetString()).IsEqualTo("trace-123");
        await Assert.That(envelope.Json.TryGetProperty("type", out _)).IsFalse();
    }

    // ---------- ApiResponse opt-in ----------

    [Test]
    public async Task ApiResponse_format_keeps_the_envelope_for_success_and_failure()
    {
        var ok = await ExecuteAsync(Result.Success("Maria").ToHttpResult(), services: HttpFormats.ApiResponse);
        var empty = await ExecuteAsync(Result.Success().ToHttpResult(), services: HttpFormats.ApiResponse);
        var failure = await ExecuteAsync(Result.Failure<string>(Error.NotFound("X", "x")).ToHttpResult(), services: HttpFormats.ApiResponse);

        await Assert.That(ok.Context.Response.StatusCode).IsEqualTo(200);
        await Assert.That(ok.Json.GetProperty("data").GetString()).IsEqualTo("Maria");
        await Assert.That(empty.Context.Response.StatusCode).IsEqualTo(200);
        await Assert.That(empty.Json.GetProperty("success").GetBoolean()).IsTrue();
        await Assert.That(failure.Context.Response.ContentType).IsEqualTo("application/json; charset=utf-8");
        await Assert.That(failure.Json.GetProperty("errors")[0].GetProperty("code").GetString()).IsEqualTo("X");
    }

    [Test]
    public async Task ApiResponse_timestamp_uses_the_TimeProvider_from_the_container()
    {
        var instant = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
        using var services = HttpFormats.Build(HttpErrorFormat.ApiResponse, s => s.AddSingleton<TimeProvider>(new ManualClock(instant)));

        var ok = await ExecuteAsync(Result.Success(1).ToHttpResult(), services: services);
        var failure = await ExecuteAsync(Result.Failure<int>(Error.NotFound("X", "x")).ToHttpResult(), services: services);

        await Assert.That(ok.Json.GetProperty("timestamp").GetDateTimeOffset()).IsEqualTo(instant);
        await Assert.That(failure.Json.GetProperty("timestamp").GetDateTimeOffset()).IsEqualTo(instant);
    }

    [Test]
    public async Task ErrorFormat_defaults_to_ProblemDetails_and_rejects_undefined_values()
    {
        await Assert.That(new CqrsAspNetCoreOptions().ErrorFormat).IsEqualTo(HttpErrorFormat.ProblemDetails);
        await Assert.That(() => new CqrsAspNetCoreOptions { ErrorFormat = (HttpErrorFormat)7 }).Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task Without_the_container_the_default_is_problem_json()
    {
        var context = new DefaultHttpContext { TraceIdentifier = "t" }; // sem RequestServices
        context.Response.Body = new MemoryStream();

        await Result.Failure(Error.NotFound("X", "x")).ToHttpResult().ExecuteAsync(context);

        await Assert.That(context.Response.ContentType).IsEqualTo("application/problem+json");
    }

    // ---------- If-Match ----------

    private static HttpRequest Request(string? ifMatch)
    {
        var context = new DefaultHttpContext();
        if (ifMatch is not null)
            context.Request.Headers.IfMatch = ifMatch;
        return context.Request;
    }

    private static readonly byte[] Version = [1, 2, 3, 4, 5, 6, 7, 8];

    [Test]
    public async Task IfMatch_that_matches_continues()
    {
        await Assert.That(Request(HttpConcurrencyExtensions.GerarETag(Version)).RequireIfMatch(Version)).IsNull();
        await Assert.That(Request("W/" + HttpConcurrencyExtensions.GerarETag(Version)).RequireIfMatch(Version)).IsNull();
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("*")]
    [Arguments("\"\"")]
    public async Task IfMatch_missing_or_wildcard_returns_428(string? header)
    {
        var failure = Request(header).RequireIfMatch(Version);

        await Assert.That(failure).IsNotNull();
        await Assert.That(failure!.StatusCode).IsEqualTo(428);
        var response = await ExecuteAsync(failure);
        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(428);
        await Assert.That(response.Json.GetProperty("codigo").GetString()).IsEqualTo("PRECONDICAO_OBRIGATORIA");
        await Assert.That(response.Json.GetProperty("type").GetString()).IsEqualTo("urn:tec:problema:precondicao-obrigatoria");
        await Assert.That(response.Json.GetProperty("title").GetString()).IsEqualTo("Precondição obrigatória");
        await Assert.That(response.Json.GetProperty("erros")[0].GetProperty("campo").GetString()).IsEqualTo("If-Match");
    }

    [Test]
    public async Task IfMatch_with_other_version_returns_412()
    {
        byte[] other = [9, 9, 9, 9, 9, 9, 9, 9];

        var failure = Request(HttpConcurrencyExtensions.GerarETag(other)).RequireIfMatch(Version);

        var response = await ExecuteAsync(failure!);
        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(412);
        await Assert.That(response.Json.GetProperty("codigo").GetString()).IsEqualTo("PRECONDICAO_FALHOU");
        await Assert.That(response.Json.GetProperty("title").GetString()).IsEqualTo("Precondição falhou");
        await Assert.That(response.Json.GetProperty("type").GetString()).IsEqualTo("urn:tec:problema:precondicao-falhou");
        await Assert.That(response.Context.Response.ContentType).IsEqualTo("application/problem+json");
    }

    [Test]
    public async Task IfMatch_invalid_token_never_matches_even_if_the_version_has_the_same_bytes()
    {
        // O valor inválido vira um token sentinela de 8 bytes 0xFF; uma versão atual igual a ele não pode "casar"
        byte[] sentinelLike = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];

        await Assert.That(Request("nao-e-base64!!").RequireIfMatch(sentinelLike)!.StatusCode).IsEqualTo(412);
        await Assert.That(Request("\"a\", \"b\"").RequireIfMatch(Version)!.StatusCode).IsEqualTo(412);
    }

    [Test]
    public async Task IfMatch_on_resource_without_version_returns_412_not_a_match()
    {
        await Assert.That(Request(HttpConcurrencyExtensions.GerarETag(Version)).RequireIfMatch(null)!.StatusCode).IsEqualTo(412);
        await Assert.That(Request(HttpConcurrencyExtensions.GerarETag(Version)).RequireIfMatch([])!.StatusCode).IsEqualTo(412);
    }

    [Test]
    public async Task IfMatch_failure_follows_the_ApiResponse_format()
    {
        var failure = Request(null).RequireIfMatch(Version)!;

        var response = await ExecuteAsync(failure, services: HttpFormats.ApiResponse);

        await Assert.That(response.Context.Response.StatusCode).IsEqualTo(428);
        await Assert.That(response.Context.Response.ContentType).IsEqualTo("application/json; charset=utf-8");
        await Assert.That(response.Json.GetProperty("errors")[0].GetProperty("code").GetString()).IsEqualTo("PRECONDICAO_OBRIGATORIA");
    }

    // ---------- OpenAPI ----------

    private static List<IProducesResponseTypeMetadata> Metadata<TResult>(HttpErrorFormat? format)
        where TResult : IEndpointMetadataProvider
    {
        var builder = new RouteEndpointBuilder(_ => Task.CompletedTask, RoutePatternFactory.Parse("/"), 0)
        {
            ApplicationServices = format is { } f ? HttpFormats.Build(f) : new ServiceCollection().BuildServiceProvider()
        };
        TResult.PopulateMetadata(((Delegate)Metadata<TResult>).Method, builder);
        return [.. builder.Metadata.OfType<IProducesResponseTypeMetadata>()];
    }

    [Test]
    public async Task OpenAPI_in_the_default_format_describes_problem_json_for_every_failure()
    {
        // Sem opções no container (e com ProblemDetails explícito): o padrão
        foreach (var metadata in new[] { Metadata<CqrsHttpResult<string>>(null), Metadata<CqrsHttpResult<string>>(HttpErrorFormat.ProblemDetails) })
        {
            await Assert.That(metadata.Single(m => m.StatusCode == 200).Type).IsEqualTo(typeof(string));
            await Assert.That(metadata.Single(m => m.StatusCode == 200).ContentTypes.ToArray()).IsEquivalentTo(new[] { "application/json" });
            var failures = metadata.Where(m => m.StatusCode >= 400).ToArray();
            await Assert.That(failures.Select(m => m.StatusCode))
                .IsEquivalentTo(new[] { 400, 401, 403, 404, 409, 422, 429, 500, 502 }, CollectionOrdering.Matching);
            await Assert.That(failures.All(m => m.Type == typeof(ProblemResponse))).IsTrue();
            await Assert.That(failures.All(m => m.ContentTypes.SequenceEqual(["application/problem+json"]))).IsTrue();
        }
    }

    [Test]
    public async Task OpenAPI_success_types_per_result_in_the_default_format()
    {
        await Assert.That(Metadata<CqrsCreatedHttpResult<Guid>>(null).Single(m => m.StatusCode == 201).Type).IsEqualTo(typeof(Guid));
        await Assert.That(Metadata<CqrsPagedHttpResult<string>>(null).Single(m => m.StatusCode == 200).Type).IsEqualTo(typeof(PagedBody<string>));
        var empty = Metadata<CqrsEmptyHttpResult>(null).Single(m => m.StatusCode < 400);
        await Assert.That(empty.StatusCode).IsEqualTo(204);
        await Assert.That(empty.Type).IsNull();
        await Assert.That(empty.ContentTypes.Any()).IsFalse();
        await Assert.That(Metadata<CqrsNoContentHttpResult>(null).Single(m => m.StatusCode < 400).StatusCode).IsEqualTo(204);
    }

    [Test]
    public async Task OpenAPI_follows_the_ApiResponse_format_when_chosen()
    {
        var empty = Metadata<CqrsEmptyHttpResult>(HttpErrorFormat.ApiResponse);
        var failures = empty.Where(m => m.StatusCode >= 400).ToArray();

        await Assert.That(empty.Single(m => m.StatusCode < 400).StatusCode).IsEqualTo(200);
        await Assert.That(failures.All(m => m.Type == typeof(TEC.Core.Responses.ApiResponse))).IsTrue();
        await Assert.That(failures.All(m => m.ContentTypes.SequenceEqual(["application/json"]))).IsTrue();
        await Assert.That(Metadata<CqrsNoContentHttpResult>(HttpErrorFormat.ApiResponse).Single(m => m.StatusCode < 400).StatusCode).IsEqualTo(204);
    }
}
