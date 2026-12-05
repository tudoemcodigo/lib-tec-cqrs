using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using TEC.Core.Responses;

namespace TEC.Cqrs.AspNetCore;

/// <summary>
/// Extensões e utilitários HTTP para concorrência otimista (cabeçalhos <c>ETag</c> e <c>If-Match</c>, RFC 9110).
/// </summary>
public static class HttpConcurrencyExtensions
{
    /// <summary>Código do erro 428 de <see cref="RequireIfMatch"/> (<c>If-Match</c> ausente ou <c>*</c>).</summary>
    public const string PreconditionRequiredCode = "PRECONDICAO_OBRIGATORIA";

    /// <summary>Código do erro 412 de <see cref="RequireIfMatch"/> (versão divergente da atual, inválida ou recurso sem versão).</summary>
    public const string PreconditionFailedCode = "PRECONDICAO_FALHOU";

    private static readonly byte[] TokenInvalido = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];

    /// <summary>Gera uma representação ETag HTTP com aspas a partir de um array de bytes (<paramref name="rowVersion"/>).</summary>
    public static string GerarETag(byte[]? rowVersion)
    {
        if (rowVersion is null || rowVersion.Length == 0)
            return "\"\"";

        return $"\"{Convert.ToBase64String(rowVersion)}\"";
    }

    /// <summary>Define o cabeçalho <c>ETag</c> na resposta HTTP a partir do <paramref name="rowVersion"/>.</summary>
    public static void SetETag(this HttpResponse response, byte[]? rowVersion)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (rowVersion is { Length: > 0 })
            response.Headers.ETag = GerarETag(rowVersion);
    }

    /// <summary>
    /// Extrai os bytes de um cabeçalho <c>If-Match</c> (suporta prefixo fraco <c>W/</c>, aspas e codificação Base64).
    /// Devolve nulo se omitido, vazio ou wildcard (<c>"*"</c>). Se o valor for inválido, devolve um token sentinela que
    /// falha em comparações seguras.
    /// </summary>
    public static byte[]? ExtrairRowVersion(string? ifMatchHeader)
    {
        if (string.IsNullOrWhiteSpace(ifMatchHeader))
            return null;

        var header = ifMatchHeader.Trim();
        if (header == "*")
            return null;

        if (header.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
            header = header[2..].Trim();

        header = header.Trim('"');

        Span<byte> buffer = stackalloc byte[32];
        if (Convert.TryFromBase64String(header, buffer, out int bytesEscritos))
            return buffer[..bytesEscritos].ToArray();

        return TokenInvalido;
    }

    /// <summary>Obtém e extrai o <c>RowVersion</c> a partir do cabeçalho <c>If-Match</c> da requisição HTTP.</summary>
    public static byte[]? GetIfMatchRowVersion(this HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExtrairRowVersion(request.Headers.IfMatch.ToString());
    }

    /// <summary>
    /// Exige o cabeçalho <c>If-Match</c> com a versão atual do recurso (RFC 9110, seção 13.1.1), para um <c>PUT</c> ou
    /// <c>PATCH</c> não sobrescrever uma alteração feita por outra requisição.
    /// </summary>
    /// <param name="request">Requisição HTTP.</param>
    /// <param name="currentRowVersion">Versão atual do recurso (a mesma usada em <see cref="GerarETag"/>).</param>
    /// <returns>
    /// <c>null</c> se a versão confere (siga com a operação). Caso contrário, a resposta a devolver, no formato de
    /// <see cref="CqrsAspNetCoreOptions.ErrorFormat"/>: HTTP 428 (<see cref="PreconditionRequiredCode"/>) se o cabeçalho
    /// faltar, vier vazio ou for <c>*</c> (não serve para impedir sobrescrita); HTTP 412 Precondition Failed (<see cref="PreconditionFailedCode"/>)
    /// se a versão divergir, for inválida ou o recurso não tiver versão.
    /// </returns>
    /// <example>
    /// <code>
    /// app.MapPut("/clientes/{id:guid}", async Task&lt;IResult&gt; (Guid id, HttpRequest request, ...) =>
    /// {
    ///     var atual = await repositorio.ObterAsync(id, ct);
    ///     if (request.RequireIfMatch(atual.RowVersion) is { } falha)
    ///         return falha;
    ///     return await sender.Send(new AtualizarClienteCommand(id, ...), ct).ToHttpResult();
    /// });
    /// </code>
    /// </example>
    public static CqrsHttpResult? RequireIfMatch(this HttpRequest request, byte[]? currentRowVersion)
    {
        ArgumentNullException.ThrowIfNull(request);

        byte[]? expected = request.GetIfMatchRowVersion();
        if (expected is not { Length: > 0 })
        {
            const string message = "Informe o cabeçalho If-Match com a versão atual do recurso.";
            return new CqrsFailureHttpResult(ApiResponse.Fail(StatusCodes.Status428PreconditionRequired, message,
                new ApiError(PreconditionRequiredCode, message, "If-Match")));
        }

        // O token sentinela (valor inválido) nunca confere, mesmo que a versão atual tenha os mesmos bytes
        if (!ReferenceEquals(expected, TokenInvalido) && currentRowVersion is { Length: > 0 }
            && CryptographicOperations.FixedTimeEquals(expected, currentRowVersion))
            return null;

        const string failed = "O recurso foi alterado por outra requisição. Obtenha a versão atual e tente novamente.";
        return new CqrsFailureHttpResult(ApiResponse.Fail(StatusCodes.Status412PreconditionFailed, failed,
            new ApiError(PreconditionFailedCode, failed, "If-Match")));
    }
}
