using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace TEC.Cqrs.AspNetCore;

/// <summary>Configuração do <c>AddAspNetCore</c>.</summary>
public sealed class CqrsAspNetCoreOptions
{
    /// <summary>
    /// Formato do corpo das respostas HTTP (resultados, <c>UseTecExceptionHandler</c> e idempotência). Padrão
    /// <see cref="HttpErrorFormat.ProblemDetails"/>: sucesso devolve o valor direto e falha devolve
    /// <c>application/problem+json</c> (RFC 9457, <see cref="ProblemResponse"/>).
    /// </summary>
    /// <remarks>
    /// <para>Para manter o formato do TEC.Cqrs 0.0.x (envelope <c>ApiResponse</c> em sucesso e em falha), use
    /// <see cref="HttpErrorFormat.ApiResponse"/>.</para>
    /// <para>O formato vale para a aplicação inteira, e o OpenAPI dos endpoints o acompanha (lido do container quando o
    /// endpoint é construído).</para>
    /// </remarks>
    /// <example>
    /// <code>
    /// .AddAspNetCore(http => http.ErrorFormat = HttpErrorFormat.ApiResponse);
    /// </code>
    /// </example>
    public HttpErrorFormat ErrorFormat
    {
        get;
        set => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Formato inválido.");
    }

    /// <summary>
    /// Metadados JSON (System.Text.Json gerado em tempo de compilação) das respostas <c>ApiResponse&lt;T&gt;</c> da
    /// aplicação (os valores devolvidos pelos endpoints e, em <see cref="HttpErrorFormat.ApiResponse"/>, os envelopes
    /// <c>ApiResponse&lt;T&gt;</c>), normalmente o <c>Default</c> de um <see cref="JsonSerializerContext"/>. Obrigatório em apps com trimming
    /// ou Native AOT; opcional nos demais.
    /// </summary>
    /// <remarks>
    /// <para>Sem resolvedor (padrão), as respostas usam o <c>JsonDefaults.Options</c> do TEC.Core (reflexão), enquanto a
    /// reflexão do System.Text.Json estiver habilitada (padrão em apps sem trimming).</para>
    /// <para>Com resolvedor, as respostas usam as mesmas convenções (camelCase, ignora nulos, acentos sem escape) com os
    /// metadados informados; o <see cref="ProblemResponse"/> e o <c>ApiResponse</c> sem dados (falhas, exception handler) já
    /// vêm incluídos. Registre no contexto os tipos devolvidos pelos endpoints (<c>ClienteDto</c>,
    /// <c>PagedBody&lt;ClienteDto&gt;</c> etc.) e, em <see cref="HttpErrorFormat.ApiResponse"/>, os envelopes
    /// (<c>ApiResponse&lt;ClienteDto&gt;</c>, <c>PagedResponse&lt;ClienteDto&gt;</c>), além dos enums com
    /// <c>JsonStringEnumConverter&lt;TEnum&gt;</c>.</para>
    /// </remarks>
    /// <example>
    /// <code>
    /// [JsonSerializable(typeof(ClienteDto))]
    /// [JsonSerializable(typeof(PagedBody&lt;ClienteDto&gt;))]
    /// internal sealed partial class AppJsonContext : JsonSerializerContext;
    ///
    /// .AddAspNetCore(http => http.JsonTypeInfoResolver = AppJsonContext.Default);
    /// </code>
    /// </example>
    public IJsonTypeInfoResolver? JsonTypeInfoResolver { get; set; }

    /// <summary>
    /// Substitui um <c>IPrincipalAccessor</c> registrado antes do <c>AddAspNetCore</c> pelo que lê o <c>HttpContext.User</c>.
    /// Padrão <c>false</c>: com um accessor registrado antes, o <c>AddAspNetCore</c> lança
    /// <see cref="InvalidOperationException"/>, para a autorização HTTP não usar outro usuário em silêncio.
    /// </summary>
    /// <remarks>
    /// Para manter o seu accessor também nas requisições HTTP (ex.: usuário de um token de serviço), não use esta opção:
    /// registre-o depois do <c>AddAspNetCore</c> com <c>services.Replace(ServiceDescriptor.Scoped&lt;IPrincipalAccessor, MeuAccessor&gt;())</c>.
    /// </remarks>
    /// <example>
    /// <code>
    /// services.AddScoped&lt;IPrincipalAccessor, UsuarioDoJobAccessor&gt;(); // registrado por um módulo compartilhado
    /// services.AddTecCqrs(...).AddAspNetCore(http => http.ReplaceExistingPrincipalAccessor = true);
    /// </code>
    /// </example>
    public bool ReplaceExistingPrincipalAccessor { get; set; }
}
