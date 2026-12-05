using TEC.Core.Common.Results;
using TEC.Core.Responses;
using TEC.Core.Responses.Pagination;

namespace TEC.Cqrs.AspNetCore;

/// <summary>
/// Converte <see cref="Result"/> em resposta HTTP, com o status definido pelo <see cref="ErrorType"/> do primeiro erro (ou
/// 500/502 se houver algum erro interno na lista). Por padrão (<see cref="HttpErrorFormat.ProblemDetails"/>), sucesso devolve o
/// valor direto e falha devolve <c>application/problem+json</c> (<see cref="ProblemResponse"/>); com
/// <see cref="HttpErrorFormat.ApiResponse"/>, o envelope <see cref="ApiResponse"/> do TEC.Core nos dois casos. Erros internos
/// (500/502) nunca expõem mensagem ou detalhes.
/// </summary>
/// <example>
/// Minimal API:
/// <code>
/// app.MapPost("/clientes", (CriarClienteCommand command, ISender sender, CancellationToken ct) =>
///     sender.Send(command, ct).ToCreatedHttpResult(id => $"/clientes/{id}"));
///
/// app.MapGet("/clientes/{id:guid}", (Guid id, ISender sender, CancellationToken ct) =>
///     sender.Send(new ObterClienteQuery(id), ct).ToHttpResult());
/// </code>
/// Controller:
/// <code>
/// [HttpGet("{id:guid}")]
/// public async Task&lt;IActionResult&gt; Obter(Guid id, CancellationToken ct) =>
///     await sender.Send(new ObterClienteQuery(id), ct).ToHttpResult();
/// </code>
/// </example>
public static class ResultHttpExtensions
{
    /// <summary>
    /// Sem valor. Sucesso: HTTP 204 sem corpo (<see cref="HttpErrorFormat.ProblemDetails"/>) ou HTTP 200 com o envelope
    /// (<see cref="HttpErrorFormat.ApiResponse"/>). Falha: status e erros conforme o tipo do erro.
    /// </summary>
    /// <param name="result">Resultado do command.</param>
    /// <param name="successMessage">Mensagem de sucesso do envelope (usada só em <see cref="HttpErrorFormat.ApiResponse"/>).</param>
    public static CqrsEmptyHttpResult ToHttpResult(this Result result, string? successMessage = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new(result, successMessage);
    }

    /// <summary>
    /// Com valor. Sucesso: HTTP 200 com o valor direto (<see cref="HttpErrorFormat.ProblemDetails"/>) ou dentro do envelope
    /// (<see cref="HttpErrorFormat.ApiResponse"/>). Falha: status e erros conforme o tipo do erro.
    /// </summary>
    /// <param name="result">Resultado da query ou do command.</param>
    /// <param name="successMessage">Mensagem de sucesso do envelope (usada só em <see cref="HttpErrorFormat.ApiResponse"/>).</param>
    public static CqrsHttpResult<T> ToHttpResult<T>(this Result<T> result, string? successMessage = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new(result, successMessage);
    }

    /// <summary>
    /// Paginado. Sucesso: HTTP 200 com os itens e o bloco <c>pagination</c> (<see cref="PagedBody{T}"/>, em
    /// <see cref="HttpErrorFormat.ProblemDetails"/>) ou com o envelope <see cref="PagedResponse{T}"/>
    /// (<see cref="HttpErrorFormat.ApiResponse"/>). Falha: status e erros conforme o tipo do erro.
    /// </summary>
    /// <param name="result">Resultado da consulta paginada.</param>
    /// <param name="successMessage">Mensagem de sucesso do envelope (usada só em <see cref="HttpErrorFormat.ApiResponse"/>).</param>
    public static CqrsPagedHttpResult<T> ToHttpResult<T>(this Result<PagedResult<T>> result, string? successMessage = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new(result, successMessage);
    }

    /// <summary>
    /// Sucesso: HTTP 201 com o valor (direto ou no envelope, conforme <see cref="CqrsAspNetCoreOptions.ErrorFormat"/>) e o
    /// cabeçalho <c>Location</c>. Falha: status e erros conforme o tipo do erro.
    /// </summary>
    /// <param name="result">Resultado do command.</param>
    /// <param name="location">
    /// Monta a URL <b>relativa</b> do recurso criado a partir do valor (ex.: <c>id =&gt; $"/clientes/{id}"</c>).
    /// </param>
    /// <param name="successMessage">Mensagem opcional de sucesso.</param>
    /// <remarks>
    /// <para>Caracteres fora do permitido em URL (espaço, acentos etc.) são escapados por segmento:
    /// <c>/clientes/João Silva</c> vira <c>/clientes/Jo%C3%A3o%20Silva</c>. Sequências <c>%XX</c> já escapadas são mantidas.</para>
    /// <para>Somente caminhos relativos iniciados por <c>/</c> são aceitos. URL absoluta, <c>//host</c>, barra invertida ou
    /// caracteres de controle (redirecionamento aberto, injeção de cabeçalho) não geram o cabeçalho: a resposta continua
    /// 201 (o command já foi confirmado), sem <c>Location</c>, e um aviso é registrado em log (sem a URL).</para>
    /// </remarks>
    public static CqrsCreatedHttpResult<T> ToCreatedHttpResult<T>(this Result<T> result, Func<T, string> location,
        string? successMessage = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(location);

        if (result.IsFailure)
            return new(result, location: null, locationRejected: false, successMessage);

        string? relative = TryCreateRelativeLocation(location(result.Value));
        return new(result, relative, locationRejected: relative is null, successMessage);
    }

    /// <summary>
    /// Caminho relativo à aplicação ("/clientes/123"), com os segmentos escapados; <c>null</c> se a URL não for um caminho
    /// relativo seguro.
    /// </summary>
    internal static string? TryCreateRelativeLocation(string? location)
    {
        // Verificado antes de escapar: nada disso pode virar um caminho "válido" por escape
        bool isRelativePath = location is ['/', ..]
            && !location.StartsWith("//", StringComparison.Ordinal)
            && !location.Contains('\\', StringComparison.Ordinal)
            && !location.Any(char.IsControl);
        if (!isRelativePath)
            return null;

        string escaped = EscapeRelativeUrl(location!);
        return escaped.StartsWith("//", StringComparison.Ordinal) || !Uri.IsWellFormedUriString(escaped, UriKind.Relative)
            ? null
            : escaped;
    }

    /// <summary>
    /// Escapa (UTF-8, <c>%XX</c>) os caracteres não permitidos no caminho, na query e no fragmento (RFC 3986), mantendo os
    /// delimitadores e as sequências <c>%XX</c> já escapadas.
    /// </summary>
    private static string EscapeRelativeUrl(string url)
    {
        var builder = new System.Text.StringBuilder(url.Length + 16);
        Span<byte> utf8 = stackalloc byte[4];

        for (int i = 0; i < url.Length; i++)
        {
            char c = url[i];

            if (c == '%' && i + 2 < url.Length && char.IsAsciiHexDigit(url[i + 1]) && char.IsAsciiHexDigit(url[i + 2]))
            {
                builder.Append(c); // já escapado
                continue;
            }

            if (IsAllowed(c))
            {
                builder.Append(c);
                continue;
            }

            // Par substituto (emoji etc.) é escapado junto; substituto isolado vira U+FFFD
            char single = char.IsSurrogate(c) ? (char)0xFFFD : c;
            int length = char.IsHighSurrogate(c) && i + 1 < url.Length && char.IsLowSurrogate(url[i + 1])
                ? System.Text.Encoding.UTF8.GetBytes(url.AsSpan(i++, 2), utf8)
                : System.Text.Encoding.UTF8.GetBytes(new ReadOnlySpan<char>(in single), utf8);

            foreach (byte b in utf8[..length])
                builder.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    // unreserved / sub-delims / ":" / "@" / "/" (RFC 3986), mais os delimitadores de query e fragmento
    private static bool IsAllowed(char c) =>
        char.IsAsciiLetterOrDigit(c)
        || c is '-' or '.' or '_' or '~' or '!' or '$' or '&' or '\'' or '(' or ')' or '*' or '+' or ',' or ';' or '='
            or ':' or '@' or '/' or '?' or '#';

    /// <inheritdoc cref="ToHttpResult(Result, string?)"/>
    public static async Task<CqrsEmptyHttpResult> ToHttpResult(this Task<Result> result, string? successMessage = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        return (await result.ConfigureAwait(false)).ToHttpResult(successMessage);
    }

    /// <inheritdoc cref="ToHttpResult{T}(Result{T}, string?)"/>
    public static async Task<CqrsHttpResult<T>> ToHttpResult<T>(this Task<Result<T>> result, string? successMessage = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        return (await result.ConfigureAwait(false)).ToHttpResult(successMessage);
    }

    /// <inheritdoc cref="ToHttpResult{T}(Result{PagedResult{T}}, string?)"/>
    public static async Task<CqrsPagedHttpResult<T>> ToHttpResult<T>(this Task<Result<PagedResult<T>>> result,
        string? successMessage = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        return (await result.ConfigureAwait(false)).ToHttpResult(successMessage);
    }

    /// <inheritdoc cref="ToCreatedHttpResult{T}(Result{T}, Func{T, string}, string?)"/>
    public static async Task<CqrsCreatedHttpResult<T>> ToCreatedHttpResult<T>(this Task<Result<T>> result,
        Func<T, string> location, string? successMessage = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        return (await result.ConfigureAwait(false)).ToCreatedHttpResult(location, successMessage);
    }

    /// <summary>Sucesso: HTTP 204 sem corpo, nos dois formatos. Falha: status e erros conforme o tipo do erro, no formato configurado.</summary>
    /// <param name="result">Resultado do command.</param>
    public static CqrsNoContentHttpResult ToNoContentHttpResult(this Result result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new(result);
    }

    /// <inheritdoc cref="ToNoContentHttpResult(Result)"/>
    public static async Task<CqrsNoContentHttpResult> ToNoContentHttpResult(this Task<Result> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return (await result.ConfigureAwait(false)).ToNoContentHttpResult();
    }
}
