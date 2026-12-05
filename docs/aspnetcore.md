[🏠 TEC.Cqrs](../README.md) › [📚 Documentação](README.md) › 🌐 ASP.NET Core

# 🌐 ASP.NET Core

> Como ligar o pipeline a uma API ASP.NET Core com o pacote `TEC.Cqrs.AspNetCore`: usuário e policies da requisição,
> `Result` convertido na resposta HTTP padronizada e exceções tratadas sem expor detalhes.

## 📑 Sumário

- [🎯 Visão geral](#-visão-geral)
- [🚀 Uso](#-uso)
  - [Registrar](#registrar)
  - [Minimal APIs](#minimal-apis)
  - [Controllers](#controllers)
  - [Formato das respostas](#formato-das-respostas)
  - [Paginação](#paginação)
  - [Recurso criado e Location](#recurso-criado-e-location)
  - [Concorrência otimista com ETag e If-Match](#concorrência-otimista-com-etag-e-if-match)
  - [Tratamento global de exceções](#tratamento-global-de-exceções)
  - [OpenAPI](#openapi)
- [⚙️ Opções](#️-opções)
- [❌ Erros](#-erros)
- [🛡️ Segurança](#️-segurança)
- [❓ Perguntas frequentes](#-perguntas-frequentes)

---

## 🎯 Visão geral

```mermaid
flowchart LR
    REQ(["HTTP"]) --> EX["UseTecExceptionHandler"]
    EX --> AUTH["UseAuthentication"]
    AUTH --> EP["Endpoint"]
    EP --> SEND["ISender.Send"]
    SEND --> PIPE["Pipeline<br/><sub>IPrincipalAccessor = HttpContext.User<br/>IRequestPolicyEvaluator = IAuthorizationService</sub>"]
    PIPE --> RES["Result"]
    RES --> MAP["ToHttpResult / ToCreatedHttpResult"]
    MAP --> JSON(["valor direto (sucesso)<br/>application/problem+json (falha)<br/><sub>status pelo ErrorType</sub>"])
    PIPE -. "exceção não tratada" .-> EX
    EX -. "500 genérico + traceId" .-> JSON
```

| Tipo | Namespace | Papel |
|---|---|---|
| `CqrsBuilderAspNetCoreExtensions.AddAspNetCore` | `TEC.Cqrs.DependencyInjection` | Registra a integração (encadeado no `AddTecCqrs`) |
| `CqrsAspNetCoreOptions` | `TEC.Cqrs.AspNetCore` | `ErrorFormat`, `JsonTypeInfoResolver`, `ReplaceExistingPrincipalAccessor` |
| `HttpErrorFormat` | `TEC.Cqrs.AspNetCore` | `ProblemDetails` (padrão) ou `ApiResponse` (envelope do 0.0.x) |
| `ResultHttpExtensions` | `TEC.Cqrs.AspNetCore` | `ToHttpResult`, `ToCreatedHttpResult` e `ToNoContentHttpResult` |
| `CqrsHttpResult` (base), `CqrsHttpResult<T>`, `CqrsEmptyHttpResult`, `CqrsPagedHttpResult<T>`, `CqrsCreatedHttpResult<T>`, `CqrsNoContentHttpResult` | `TEC.Cqrs.AspNetCore` | Resultados HTTP (`IResult` e `IActionResult`) com metadados OpenAPI |
| `ProblemResponse`, `ProblemError`, `PagedBody<T>` | `TEC.Cqrs.AspNetCore` | Corpos do formato `ProblemDetails` (falha, erro individual e página de sucesso) |
| `HttpConcurrencyExtensions` | `TEC.Cqrs.AspNetCore` | `ETag` e `If-Match` para concorrência otimista (`RequireIfMatch` exige o `If-Match`) |
| `ApplicationBuilderExtensions.UseTecExceptionHandler` | `TEC.Cqrs.AspNetCore` | Tratamento global de exceções |
| `AddIdempotency`, `UseTecIdempotency`, `.WithIdempotency()` | `TEC.Cqrs.AspNetCore` (`.Idempotency`) | Idempotência por `Idempotency-Key` ([🔁 Idempotência](idempotencia.md)) |

> [!IMPORTANT]
> Use o `TEC.Cqrs.AspNetCore` **na mesma versão** do `TEC.Cqrs` (e do `TEC.Cqrs.FluentValidation`): ele usa tipos
> internos do núcleo e é publicado junto com ele.

---

## 🚀 Uso

### Registrar

```csharp
using TEC.Cqrs.AspNetCore;
using TEC.Cqrs.DependencyInjection;

builder.Services.AddAuthentication().AddJwtBearer();
builder.Services.AddAuthorization(o => o.AddPolicy("CustomersWrite", p => p.RequireRole("Admin")));

builder.Services.AddTecCqrs(options => options.RegisterServicesFromAssemblyContaining<Program>())
    .AddFluentValidation()
    .AddAspNetCore();

var app = builder.Build();
app.UseTecExceptionHandler();   // antes dos demais middlewares
app.UseAuthentication();
app.UseAuthorization();
```

O `.AddAspNetCore()`:

- registra o `IHttpContextAccessor` e um `IPrincipalAccessor` que lê o `HttpContext.User`;
- registra (se não houver outro) um `IRequestPolicyEvaluator` que avalia as policies de `[AuthorizeRequest(Policy = ...)]`
  pelo `IAuthorizationService`, passando a requisição como recurso;
- com `JsonTypeInfoResolver`, passa a serializar as respostas com os metadados informados;
- com `ErrorFormat`, define o formato de **todas** as respostas do pacote (resultados, exception handler e idempotência);
- registra um `IHostedService` que, na subida, verifica os commands sem validador (`RequireValidatorForCommands`): a
  aplicação não sobe e a exceção lista os commands.

As respostas de `ToHttpResult`/`ToCreatedHttpResult` são serializadas antes de escritas e a escrita não é cancelada pelo
`RequestAborted`: a operação já foi executada, e uma desconexão do cliente só descarta o corpo (sem exceção para os
middlewares acima, como o de idempotência).

### Minimal APIs

```csharp
app.MapPost("/clientes", (CreateCustomerCommand command, ISender sender, CancellationToken ct) =>
    sender.Send(command, ct).ToCreatedHttpResult(id => $"/clientes/{id}"));

app.MapGet("/clientes/{id:guid}", (Guid id, ISender sender, CancellationToken ct) =>
    sender.Send(new GetCustomerQuery(id), ct).ToHttpResult());

app.MapDelete("/clientes/{id:guid}", (Guid id, ISender sender, CancellationToken ct) =>
    sender.Send(new DeactivateCustomerCommand(id), ct).ToHttpResult("Cliente inativado."));
```

As extensões existem para `Result`, `Result<T>`, `Result<PagedResult<T>>` e para as respectivas `Task<...>`, com uma
mensagem de sucesso opcional (`successMessage`). `ToNoContentHttpResult()` (para `Result` e `Task<Result>`) responde 204
sem corpo em sucesso e o envelope de falha nos demais casos (o `StatusCode` do resultado é o mesmo escrito na resposta,
com o mapeamento do `ApiResponse.FromResult`: um erro interno em qualquer posição vira 500):

```csharp
app.MapDelete("/clientes/{id:guid}/cache", (Guid id, ISender sender, CancellationToken ct) =>
    sender.Send(new ClearCustomerCacheCommand(id), ct).ToNoContentHttpResult());
```

### Controllers

```csharp
[ApiController]
[Route("clientes")]
public sealed class CustomersController(ISender sender) : ControllerBase
{
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        await sender.Send(new GetCustomerQuery(id), ct).ToHttpResult();
}
```

Os resultados (`CqrsHttpResult<T>` etc.) implementam `IResult` e `IActionResult`: o mesmo código serve aos dois modelos.

### Formato das respostas

O formato é escolhido uma vez, em `CqrsAspNetCoreOptions.ErrorFormat`, e vale para `ToHttpResult`, `UseTecExceptionHandler`
e a idempotência. O padrão é `HttpErrorFormat.ProblemDetails`.

| Resultado | Status | Corpo (`ProblemDetails`, padrão) | Corpo (`ApiResponse`, opt-in) |
|---|:---:|---|---|
| `Result` de sucesso | 204 (`ApiResponse`: 200) | Sem corpo | `success`, `statusCode`, `message` (opcional), `timestamp` |
| `Result<T>` de sucesso | 200 | O valor `T`, direto | Envelope + `data` |
| `Result<PagedResult<T>>` de sucesso | 200 | `{ "items": [...], "pagination": {...} }` (`PagedBody<T>`) | `PagedResponse<T>` (`data` + `pagination`) |
| `ToCreatedHttpResult` de sucesso | 201 + `Location` | O valor `T`, direto | Envelope + `data` |
| `ToNoContentHttpResult` de sucesso | 204 | Sem corpo | Sem corpo |
| Falha | pelo `ErrorType` do primeiro erro | `application/problem+json` (abaixo) | `errors` (`code`, `message`, `field`), `traceId` |
| Falha com algum erro interno (`Failure`/`ExternalService`) | 500 / 502 | Só `type`, `title`, `status`, `instance`, `traceId` | Mensagem genérica, **sem** `errors` |

#### Falha em `application/problem+json` (RFC 9457)

```json
{
  "type": "urn:tec:problema:cliente-nao-encontrado",
  "title": "Recurso não encontrado",
  "status": 404,
  "detail": "Cliente não encontrado.",
  "instance": "/clientes/42",
  "codigo": "CLIENTE_NAO_ENCONTRADO",
  "erros": [ { "codigo": "CLIENTE_NAO_ENCONTRADO", "mensagem": "Cliente não encontrado." } ],
  "traceId": "4bf92f3577b34da6a3ce929d0e0e4736"
}
```

(`campo` e as demais propriedades nulas são omitidas; o JSON é camelCase, na ordem acima, com acentos sem escape.)

| Propriedade | Valor |
|---|---|
| `type` | `urn:tec:problema:` + código do primeiro erro em minúsculas (`_`, espaço e qualquer caractere fora de `a-z`/`0-9` viram `-`). Sem código aproveitável: `about:blank` |
| `title` | Fixo por status, em pt-BR: 400 *Requisição inválida*, 401 *Não autenticado*, 403 *Acesso negado*, 404 *Recurso não encontrado*, 409 *Conflito*, 412 *Precondição falhou*, 422 *Regra de negócio violada*, 428 *Precondição obrigatória*, 429 *Muitas requisições*, 500 *Erro interno*, 502 *Serviço externo indisponível* |
| `status` | O mapeamento `ErrorType` → status do TEC.Core (`400`, `401`, `403`, `404`, `409`, `422`, `429`, `500`, `502`; o `If-Match` usa também 428 e 412) |
| `detail` | Mensagem do primeiro erro |
| `instance` | Caminho da requisição (com o `PathBase`), **sem** a query string |
| `codigo` | Código do primeiro erro |
| `erros` | Todos os erros (`codigo`, `mensagem`, `campo`); um por campo, na validação |
| `traceId` | `Activity.Current.TraceId` ou, sem ela, `HttpContext.TraceIdentifier` |

Falhas internas (500 e 502, inclusive quando só **um** erro da lista é interno) saem sem `detail`, `codigo` e `erros`, com
`type` `about:blank` e o título genérico: a mensagem, o código e a exceção ficam só nos logs.

> [!NOTE]
> O JSON do `ProblemResponse` é escrito pelo próprio pacote (metadados gerados em compilação), sem depender do
> `IProblemDetailsService` nem do `AddProblemDetails()` da aplicação: o formato é o mesmo em qualquer host.

#### Voltar ao envelope `ApiResponse`

```csharp
.AddAspNetCore(http => http.ErrorFormat = HttpErrorFormat.ApiResponse);
```

O comportamento é o do 0.0.x: `ApiResponse` do TEC.Core em sucesso e em falha (`application/json; charset=utf-8`),
serializado com as convenções do `JsonDefaults` (camelCase, ignora nulos, acentos sem escape):

```json
{
  "success": false,
  "statusCode": 404,
  "message": "Cliente não encontrado.",
  "errors": [ { "code": "CLIENTE_NAO_ENCONTRADO", "message": "Cliente não encontrado." } ],
  "timestamp": "2026-10-07T12:00:00+00:00",
  "traceId": "4bf92f3577b34da6a3ce929d0e0e4736"
}
```

O `timestamp` usa o `TimeProvider` do container, se registrado (testes determinísticos), ou o relógio do sistema.
`successMessage` das extensões só vale neste formato.

### Paginação

Uma query que retorna `PagedResult<T>` vira, por padrão, um `PagedBody<T>` com `items` e o bloco `pagination` (com
`ErrorFormat = ApiResponse`, o `PagedResponse<T>` com `data` e `pagination`):

```csharp
[AuthorizeRequest]
public sealed record ListCustomersQuery(int Page, int PageSize) : IQuery<PagedResult<CustomerDto>>;

app.MapGet("/clientes", (int? page, int? pageSize, ISender sender, CancellationToken ct) =>
    sender.Send(new ListCustomersQuery(page ?? 1, pageSize ?? 20), ct).ToHttpResult());
```

```json
{
  "items": [ { "id": "…", "name": "Maria" } ],
  "pagination": { "page": 1, "pageSize": 20, "totalItems": 1, "totalPages": 1, "hasPreviousPage": false, "hasNextPage": false }
}
```

Em falha, a resposta é a mesma de qualquer falha (sem `items` nem `pagination`).

### Recurso criado e Location

`ToCreatedHttpResult(location)` monta o `Location` a partir do valor criado. Regras:

| URL informada | Resultado |
|---|---|
| `/clientes/123` | `Location: /clientes/123` |
| `/clientes/João Silva` | `Location: /clientes/Jo%C3%A3o%20Silva` (escapado por segmento; `%XX` já escapado é mantido) |
| `https://outro.site/x`, `//host/x`, com `\` ou caractere de controle | **Sem** `Location` (redirecionamento aberto ou injeção de cabeçalho); resposta continua 201 e um aviso vai para o log, sem a URL |

### Concorrência otimista com ETag e If-Match

`HttpConcurrencyExtensions` (namespace `TEC.Cqrs.AspNetCore`) converte o `RowVersion` de uma entidade em `ETag` e lê o
`If-Match` da requisição:

| Membro | O que faz |
|---|---|
| `GerarETag(byte[]? rowVersion)` | `ETag` entre aspas, com o `rowVersion` em Base64; `null` ou vazio gera `""` |
| `response.SetETag(rowVersion)` | Define o cabeçalho `ETag`; sem `rowVersion` (`null` ou vazio), não define nada |
| `request.GetIfMatchRowVersion()` / `ExtrairRowVersion(string?)` | Devolve os bytes do `If-Match` (aceita aspas e o prefixo `W/`, até 32 bytes). Cabeçalho ausente, vazio ou `*` devolve `null`; valor que não é Base64 válido devolve um token sentinela que não coincide com nenhum `RowVersion` real |

`request.RequireIfMatch(currentRowVersion)` exige o `If-Match` num `PUT`/`PATCH` (RFC 9110, seção 13.1.1) e devolve `null` se a
versão confere, ou a resposta de falha, no formato configurado:

| Situação | Resposta | `codigo` |
|---|:---:|---|
| `If-Match` ausente, vazio ou `*` (não impede sobrescrita) | 428 Precondition Required | `PRECONDICAO_OBRIGATORIA` |
| Versão diferente da atual, valor inválido ou recurso sem versão | 412 Precondition Failed | `PRECONDICAO_FALHOU` |
| Versão igual à atual | `null`: siga com a operação | |

```csharp
app.MapPut("/clientes/{id:guid}", async Task<IResult> (Guid id, UpdateCustomerBody body, HttpRequest request,
    ICustomerReader reader, ISender sender, CancellationToken ct) =>
{
    var current = await reader.GetAsync(id, ct);
    if (request.RequireIfMatch(current.RowVersion) is { } failure)
        return failure;

    return await sender.Send(new UpdateCustomerCommand(id, body.Name), ct).ToHttpResult();
});
```

A comparação é em tempo constante. A verificação **não** é atômica com a gravação: o handler ainda deve gravar com o
`RowVersion` esperado (concorrência do TEC.ORM), que é o que fecha a janela entre a leitura e a escrita.

### Tratamento global de exceções

```csharp
app.UseTecExceptionHandler();
```

| Exceção | Resposta | Log |
|---|---|---|
| `AppException` (TEC.Core) | Status e erros da própria exceção | Só se o erro for interno |
| Reconhecida por um `IExceptionErrorMapper` (ex.: `FluentValidation.ValidationException`) | Erros mapeados (400 por campo, na validação) | Só se algum erro for interno |
| `BadHttpRequestException` (JSON malformado, corpo grande demais) | Status 4xx da exceção, mensagem genérica (`Requisição inválida.`, `O corpo da requisição excede o tamanho máximo permitido.`...) | Não |
| Qualquer outra | 500 genérico (`Erro interno`; no `ApiResponse`, `Ocorreu um erro interno. Tente novamente mais tarde.`) | Sim, **uma vez** |

A resposta segue o `ErrorFormat` (problem+json por padrão).

Exceções já registradas pelo pipeline do mediator não são registradas de novo: o middleware usa o `UseExceptionHandler`
do ASP.NET Core com `SuppressDiagnosticsCallback`.

> [!TIP]
> Num tratamento global próprio, use `CqrsDiagnostics.IsExceptionLogged(exception)` para não registrar duas vezes uma
> exceção que o pipeline já registrou.

### OpenAPI

Os resultados implementam `IEndpointMetadataProvider`: sem `.Produces(...)`, o OpenAPI do endpoint descreve o sucesso e as
falhas 400, 401, 403, 404, 409, 422, 429, 500 e 502.

O metadado **acompanha o `ErrorFormat`**: ele é montado quando o endpoint é construído e lê as opções do container da
aplicação (`EndpointBuilder.ApplicationServices`), então basta configurar `ErrorFormat` uma vez.

| `ErrorFormat` | Sucesso | Falhas |
|---|---|---|
| `ProblemDetails` (padrão, e quando o `AddAspNetCore` não foi chamado) | `T` / `PagedBody<T>` (`application/json`); 204 sem corpo | `ProblemResponse` (`application/problem+json`) |
| `ApiResponse` | `ApiResponse<T>` / `PagedResponse<T>` / `ApiResponse` (`application/json`) | `ApiResponse` (`application/json`) |

> [!NOTE]
> Limitação: um `EndpointBuilder` sem container (construído à mão, fora do host) cai no padrão `ProblemDetails`. O formato
> não muda por requisição, então não há como o OpenAPI divergir do que é escrito em um host configurado.

---

## ⚙️ Opções

| Opção (`CqrsAspNetCoreOptions`) | Padrão | Descrição |
|---|---|---|
| `ErrorFormat` | `HttpErrorFormat.ProblemDetails` | Formato das respostas: `ProblemDetails` (valor direto + `application/problem+json`) ou `ApiResponse` (envelope do 0.0.x) |
| `JsonTypeInfoResolver` | `null` | Metadados JSON gerados em compilação (o `Default` de um `JsonSerializerContext`) dos valores devolvidos (`T`, `PagedBody<T>`) e, em `ApiResponse`, dos envelopes `ApiResponse<T>`/`PagedResponse<T>`. **Obrigatório** com trimming ou Native AOT; sem ele, usa o `JsonDefaults.Options` do TEC.Core (reflexão) |
| `ReplaceExistingPrincipalAccessor` | `false` | Substitui um `IPrincipalAccessor` registrado **antes** do `AddAspNetCore` pelo do `HttpContext`. Com `false`, um accessor registrado antes faz a chamada falhar |

```csharp
.AddAspNetCore(http =>
{
    http.ErrorFormat = HttpErrorFormat.ProblemDetails;     // padrão; ApiResponse mantém o envelope do 0.0.x
    http.JsonTypeInfoResolver = AppJsonContext.Default;   // AOT: veja aot.md
    http.ReplaceExistingPrincipalAccessor = false;
});
```

Para manter o **seu** accessor também nas requisições HTTP (ex.: TEC.Security), não use `ReplaceExistingPrincipalAccessor`:
registre-o **depois** do `AddAspNetCore` com `services.Replace(...)` ([🔑 Autorização](autorizacao.md#integração-com-o-tecsecurity)).

---

## ❌ Erros

| Exceção | Quando | O que fazer |
|---|---|---|
| `InvalidOperationException` "AddAspNetCore já foi chamado" | Segunda chamada | Configure tudo numa chamada |
| `InvalidOperationException` "Já existe um IPrincipalAccessor registrado (...) antes do AddAspNetCore()" | Accessor registrado antes | Remova, use `ReplaceExistingPrincipalAccessor = true` ou registre o seu depois com `Replace` |
| `InvalidOperationException` "...usa a policy '...', mas o IAuthorizationService não está registrado" | Policy sem `AddAuthorization` | Chame `services.AddAuthorization(...)` |
| `InvalidOperationException` "Sem metadados JSON para '...'" | Valor (ou envelope) fora do `JsonTypeInfoResolver` (trimming/AOT) | Inclua `[JsonSerializable(typeof(T))]` (e, em `ApiResponse`, `ApiResponse<T>`) no contexto |

---

## 🛡️ Segurança

> [!CAUTION]
> Os endpoints do exemplo (`samples/`) não usam `.RequireAuthorization()` para exercitar a autorização do pipeline. Numa
> API real, use **as duas camadas**: a do endpoint barra cedo e a do pipeline protege o caso de uso em qualquer entrada.

- Respostas 500/502 nunca levam mensagem, código, stack trace nem erros internos (em `problem+json`, só `type` `about:blank`, `title` genérico, `status`, `instance` e `traceId`).
- O `instance` do `problem+json` é o caminho da requisição **sem** a query string (tokens e CPFs em query nunca voltam na resposta).
- Erros de cliente (4xx) não são registrados como erro (sem alertas falsos).
- Limite o corpo das requisições no Kestrel (`MaxRequestBodySize`): o excesso vira 413 com mensagem genérica.
- `Location` só aceita caminhos relativos seguros.

---

## ❓ Perguntas frequentes

<details>
<summary>Preciso do <code>UseTecExceptionHandler</code> se os handlers só retornam <code>Result</code>?</summary>

Sim: ele cobre bugs, banco fora do ar, JSON malformado e exceções de middlewares, garantindo o mesmo formato de erro e nenhuma
mensagem interna na resposta.

</details>

<details>
<summary>Como devolver um status que não vem do <code>ErrorType</code> (ex.: 202)?</summary>

Use os resultados do ASP.NET Core diretamente (`Results.Accepted(...)`) no endpoint, a partir do `Result`. As extensões do
pacote cobrem o fluxo comum (200, 201 e as falhas).

</details>

<details>
<summary>Como ler o status de <code>ToHttpResult()</code> num teste de controller?</summary>

`ToHttpResult()` devolve um `CqrsHttpResult` (ou derivado), que implementa `IStatusCodeHttpResult` (de `Microsoft.AspNetCore.Http`)
e `IActionResult`, mas **não** `IStatusCodeActionResult` do MVC. Converter para `IStatusCodeActionResult` dá `null` e
todo teste de status falha:

```csharp
int? Status(IActionResult resposta) => (resposta as IStatusCodeHttpResult)?.StatusCode;   // certo
// (resposta as IStatusCodeActionResult)?.StatusCode                                      // sempre null
```

`StatusCode` é o status da falha ou o de sucesso; só `ToHttpResult()` de um `Result` sem valor devolve `null` em sucesso
(204 ou 200, conforme o `ErrorFormat`, só conhecido na execução). Para o corpo e o contrato HTTP completo (rota,
autenticação, `ETag`, `If-Match`, idempotência), prefira o teste de integração pela API em memória (`WebApplicationFactory`).

</details>

---
⬅️ [💾 Transação](transacao.md) · [📚 Índice](README.md) · [🔁 Idempotência](idempotencia.md) ➡️
