using System.Buffers;
using System.Collections;
using System.Security.Claims;
using System.Text.Json;
using Celly.Interpreter;
using Celly.Providers;
using Celly.Types;
using Celly.Values;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Primitives;

namespace Celly.Json.AspNetCore;

/// <summary>
/// A lazy, zero-dictionary-allocation <see cref="IActivation"/> over an ASP.NET Core <see cref="HttpContext"/>,
/// exposing <c>request</c>, <c>user</c>, and optionally <c>body</c> (parsed <see cref="JsonDocument"/>).
/// </summary>
public sealed class HttpContextActivation : IActivation, IDisposable
{
    private readonly HttpContext _httpContext;
    private readonly CelJsonOptions _jsonOptions;
    private readonly IActivation? _fallback;
    private readonly JsonDocument? _ownedBodyDoc;
    private readonly bool _hasBody;
    private readonly JsonElement _bodyElement;

    private CelValue? _requestCache;
    private CelValue? _userCache;
    private CelValue? _bodyCache;

    /// <summary>
    /// Creates an activation over <paramref name="httpContext"/> without parsing the request body.
    /// </summary>
    public HttpContextActivation(
        HttpContext httpContext,
        CelJsonOptions? jsonOptions = null,
        IActivation? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        _httpContext = httpContext;
        _jsonOptions = jsonOptions ?? CelJsonOptions.Default;
        _fallback = fallback;
    }

    private HttpContextActivation(
        HttpContext httpContext,
        JsonDocument? ownedBodyDoc,
        CelJsonOptions jsonOptions,
        IActivation? fallback)
    {
        _httpContext = httpContext;
        _ownedBodyDoc = ownedBodyDoc;
        _jsonOptions = jsonOptions;
        _fallback = fallback;
        if (ownedBodyDoc is not null)
        {
            _hasBody = true;
            _bodyElement = ownedBodyDoc.RootElement;
        }
    }

    /// <summary>
    /// Creates an <see cref="HttpContextActivation"/>, optionally buffering and parsing the JSON request body
    /// (and rewinding <see cref="HttpRequest.Body"/> so downstream handlers can still read it).
    /// </summary>
    public static async ValueTask<HttpContextActivation> CreateAsync(
        HttpContext httpContext,
        bool parseJsonBody,
        CelJsonOptions? jsonOptions = null,
        long maxJsonBodyBytes = 1024 * 1024,
        IActivation? fallback = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        CelJsonOptions opts = jsonOptions ?? CelJsonOptions.Default;

        if (!parseJsonBody)
        {
            return new HttpContextActivation(httpContext, ownedBodyDoc: null, opts, fallback);
        }

        JsonDocument? bodyDoc = await TryReadJsonBodyAsync(httpContext, maxJsonBodyBytes, cancellationToken).ConfigureAwait(false);
        return new HttpContextActivation(httpContext, bodyDoc, opts, fallback);
    }

    /// <summary>
    /// Buffers, parses, and rewinds a JSON request body if present and within <paramref name="maxBytes"/>.
    /// Returns <see langword="null"/> if the request has no JSON body or exceeds <paramref name="maxBytes"/>.
    /// </summary>
    public static async ValueTask<JsonDocument?> TryReadJsonBodyAsync(
        HttpContext httpContext,
        long maxBytes = 1024 * 1024,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        HttpRequest req = httpContext.Request;

        if (req.ContentLength is 0 || req.ContentLength > maxBytes)
        {
            return null;
        }

        if (req.ContentType is null || !req.HasJsonContentType())
        {
            return null;
        }

        req.EnableBuffering();
        if (req.Body.CanSeek)
        {
            req.Body.Position = 0;
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(4096);
        try
        {
            var writer = new ArrayBufferWriter<byte>(req.ContentLength is > 0 and <= 65536 ? checked((int)req.ContentLength.Value) : 4096);
            long totalRead = 0;

            int bytesRead;
            while ((bytesRead = await req.Body.ReadAsync(rented, cancellationToken).ConfigureAwait(false)) > 0)
            {
                totalRead += bytesRead;
                if (totalRead > maxBytes)
                {
                    return null;
                }

                writer.Write(rented.AsSpan(0, bytesRead));
            }

            if (totalRead == 0)
            {
                return null;
            }

            return JsonDocument.Parse(writer.WrittenMemory);
        }
        catch (JsonException)
        {
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
            if (req.Body.CanSeek)
            {
                req.Body.Position = 0;
            }
        }
    }

    /// <inheritdoc />
    public bool TryFind(string name, out CelValue value)
    {
        switch (name)
        {
            case "request":
                value = _requestCache ??= new HttpRequestCelValue(_httpContext.Request);
                return true;

            case "user":
                value = _userCache ??= new ClaimsPrincipalCelValue(_httpContext.User);
                return true;

            case "body":
                value = _bodyCache ??= _hasBody
                    ? CelJsonValue.From(_bodyElement, _jsonOptions)
                    : NullValue.Instance;
                return true;
        }

        if (_fallback is not null)
        {
            return _fallback.TryFind(name, out value);
        }

        value = NullValue.Instance;
        return false;
    }

    /// <inheritdoc />
    public void Dispose() => _ownedBodyDoc?.Dispose();

    private sealed class HttpRequestCelValue(HttpRequest request) : CelValue, IStructValue, IIndexerValue, IContainsTester
    {
        private readonly HttpRequest _request = request;
        private CelValue? _headersCache;
        private CelValue? _queryCache;
        private CelValue? _routeCache;

        public override CelType Type => CelType.MapDyn;

        public CelValue GetField(string name) => name switch
        {
            "method" => StringValue.Of(_request.Method),
            "path" => StringValue.Of(_request.Path.Value ?? string.Empty),
            "scheme" => StringValue.Of(_request.Scheme),
            "host" => StringValue.Of(_request.Host.Value ?? string.Empty),
            "contentType" => _request.ContentType is not null ? StringValue.Of(_request.ContentType) : NullValue.Instance,
            "headers" => _headersCache ??= new HeaderDictionaryCelValue(_request.Headers),
            "query" => _queryCache ??= new QueryCollectionCelValue(_request.Query),
            "route" => _routeCache ??= new RouteValuesCelValue(_request.RouteValues),
            _ => ErrorValue.NoSuchKey(StringValue.Of(name)),
        };

        public CelValue HasField(string name) => BoolValue.Of(name is "method" or "path" or "scheme" or "host" or "contentType" or "headers" or "query" or "route");

        public CelValue Get(CelValue index) => index is StringValue s ? GetField(s.Value) : ErrorValue.NoSuchKey(index);

        public CelValue Contains(CelValue element) => element is StringValue s ? HasField(s.Value) : BoolValue.False;

        public override bool EqualTo(CelValue other) => ReferenceEquals(this, other);

        public override object ToNative() => _request;
    }

    private sealed class HeaderDictionaryCelValue(IHeaderDictionary headers) : CelValue, IStructValue, IIndexerValue, IContainsTester, ISizedValue, IIterableValue
    {
        private readonly IHeaderDictionary _headers = headers;

        public override CelType Type => CelType.MapDyn;

        public CelValue GetField(string name)
            => _headers.TryGetValue(name, out StringValues val)
                ? StringValue.Of(val.ToString())
                : ErrorValue.NoSuchKey(StringValue.Of(name));

        public CelValue HasField(string name) => BoolValue.Of(_headers.ContainsKey(name));

        public CelValue Get(CelValue index) => index is StringValue s ? GetField(s.Value) : ErrorValue.NoSuchKey(index);

        public CelValue Contains(CelValue element) => element is StringValue s ? HasField(s.Value) : BoolValue.False;

        public CelValue Size() => IntValue.Of(_headers.Count);

        public IEnumerable<CelValue> Iterate()
        {
            foreach (KeyValuePair<string, StringValues> kvp in _headers)
            {
                yield return StringValue.Of(kvp.Key);
            }
        }

        public override bool EqualTo(CelValue other) => ReferenceEquals(this, other);

        public override object ToNative() => _headers;
    }

    private sealed class QueryCollectionCelValue(IQueryCollection query) : CelValue, IStructValue, IIndexerValue, IContainsTester, ISizedValue, IIterableValue
    {
        private readonly IQueryCollection _query = query;

        public override CelType Type => CelType.MapDyn;

        public CelValue GetField(string name)
            => _query.TryGetValue(name, out StringValues val)
                ? StringValue.Of(val.ToString())
                : ErrorValue.NoSuchKey(StringValue.Of(name));

        public CelValue HasField(string name) => BoolValue.Of(_query.ContainsKey(name));

        public CelValue Get(CelValue index) => index is StringValue s ? GetField(s.Value) : ErrorValue.NoSuchKey(index);

        public CelValue Contains(CelValue element) => element is StringValue s ? HasField(s.Value) : BoolValue.False;

        public CelValue Size() => IntValue.Of(_query.Count);

        public IEnumerable<CelValue> Iterate()
        {
            foreach (KeyValuePair<string, StringValues> kvp in _query)
            {
                yield return StringValue.Of(kvp.Key);
            }
        }

        public override bool EqualTo(CelValue other) => ReferenceEquals(this, other);

        public override object ToNative() => _query;
    }

    private sealed class RouteValuesCelValue(RouteValueDictionary routeValues) : CelValue, IStructValue, IIndexerValue, IContainsTester, ISizedValue, IIterableValue
    {
        private readonly RouteValueDictionary _routeValues = routeValues;

        public override CelType Type => CelType.MapDyn;

        public CelValue GetField(string name)
            => _routeValues.TryGetValue(name, out object? val)
                ? val is null ? NullValue.Instance : StringValue.Of(val.ToString() ?? string.Empty)
                : ErrorValue.NoSuchKey(StringValue.Of(name));

        public CelValue HasField(string name) => BoolValue.Of(_routeValues.ContainsKey(name));

        public CelValue Get(CelValue index) => index is StringValue s ? GetField(s.Value) : ErrorValue.NoSuchKey(index);

        public CelValue Contains(CelValue element) => element is StringValue s ? HasField(s.Value) : BoolValue.False;

        public CelValue Size() => IntValue.Of(_routeValues.Count);

        public IEnumerable<CelValue> Iterate()
        {
            foreach (KeyValuePair<string, object?> kvp in _routeValues)
            {
                yield return StringValue.Of(kvp.Key);
            }
        }

        public override bool EqualTo(CelValue other) => ReferenceEquals(this, other);

        public override object ToNative() => _routeValues;
    }

    private sealed class ClaimsPrincipalCelValue(ClaimsPrincipal principal) : CelValue, IStructValue, IIndexerValue, IContainsTester
    {
        private readonly ClaimsPrincipal _principal = principal;
        private CelValue? _rolesCache;
        private CelValue? _claimsCache;

        public override CelType Type => CelType.MapDyn;

        public CelValue GetField(string name) => name switch
        {
            "authenticated" => BoolValue.Of(_principal.Identity?.IsAuthenticated == true),
            "name" => _principal.Identity?.Name is string n ? StringValue.Of(n) : NullValue.Instance,
            "authenticationType" => _principal.Identity?.AuthenticationType is string auth ? StringValue.Of(auth) : NullValue.Instance,
            "roles" => _rolesCache ??= new PrincipalRolesListValue(_principal),
            "claims" => _claimsCache ??= new PrincipalClaimsMapValue(_principal),
            _ => ErrorValue.NoSuchKey(StringValue.Of(name)),
        };

        public CelValue HasField(string name) => BoolValue.Of(name is "authenticated" or "name" or "authenticationType" or "roles" or "claims");

        public CelValue Get(CelValue index) => index is StringValue s ? GetField(s.Value) : ErrorValue.NoSuchKey(index);

        public CelValue Contains(CelValue element) => element is StringValue s ? HasField(s.Value) : BoolValue.False;

        public override bool EqualTo(CelValue other) => ReferenceEquals(this, other);

        public override object ToNative() => _principal;
    }

    private sealed class PrincipalRolesListValue : ListValue, IContainsTester
    {
        private readonly ClaimsPrincipal _principal;

        public PrincipalRolesListValue(ClaimsPrincipal principal)
            : base(new LazyRolesList(principal))
        {
            _principal = principal;
        }

        CelValue IContainsTester.Contains(CelValue element)
            => element is StringValue s
                ? BoolValue.Of(_principal.IsInRole(s.Value))
                : BoolValue.False;

        private sealed class LazyRolesList(ClaimsPrincipal principal) : IReadOnlyList<CelValue>
        {
            private readonly ClaimsPrincipal _principal = principal;
            private List<CelValue>? _materialized;

            private List<CelValue> Materialize()
            {
                if (_materialized is not null)
                {
                    return _materialized;
                }

                var list = new List<CelValue>();
                foreach (Claim claim in _principal.Claims)
                {
                    if (string.Equals(claim.Type, ClaimTypes.Role, StringComparison.Ordinal) ||
                        string.Equals(claim.Type, "role", StringComparison.Ordinal))
                    {
                        list.Add(StringValue.Of(claim.Value));
                    }
                }

                return _materialized = list;
            }

            public int Count => Materialize().Count;

            public CelValue this[int index] => Materialize()[index];

            public IEnumerator<CelValue> GetEnumerator() => Materialize().GetEnumerator();

            IEnumerator IEnumerable.GetEnumerator() => Materialize().GetEnumerator();
        }
    }

    private sealed class PrincipalClaimsMapValue(ClaimsPrincipal principal) : CelValue, IStructValue, IIndexerValue, IContainsTester, ISizedValue, IIterableValue
    {
        private readonly ClaimsPrincipal _principal = principal;

        public override CelType Type => CelType.MapDyn;

        public CelValue GetField(string name)
        {
            Claim? claim = _principal.FindFirst(name);
            return claim is not null
                ? StringValue.Of(claim.Value)
                : ErrorValue.NoSuchKey(StringValue.Of(name));
        }

        public CelValue HasField(string name) => BoolValue.Of(_principal.HasClaim(c => string.Equals(c.Type, name, StringComparison.Ordinal)));

        public CelValue Get(CelValue index) => index is StringValue s ? GetField(s.Value) : ErrorValue.NoSuchKey(index);

        public CelValue Contains(CelValue element) => element is StringValue s ? HasField(s.Value) : BoolValue.False;

        public CelValue Size()
        {
            long count = 0;
            foreach (Claim _ in _principal.Claims)
            {
                count++;
            }

            return IntValue.Of(count);
        }

        public IEnumerable<CelValue> Iterate()
        {
            foreach (Claim claim in _principal.Claims)
            {
                yield return StringValue.Of(claim.Type);
            }
        }

        public override bool EqualTo(CelValue other) => ReferenceEquals(this, other);

        public override object ToNative() => _principal;
    }
}
