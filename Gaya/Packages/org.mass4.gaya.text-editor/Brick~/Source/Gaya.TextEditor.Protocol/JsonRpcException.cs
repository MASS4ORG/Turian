namespace Gaya.TextEditor.Protocol;

/// <summary>A JSON-RPC error: what an answer carried back for a request, or what a request handler throws to answer with one.</summary>
public sealed class JsonRpcException : Exception
{
    /// <summary>The error's code, one of <see cref="JsonRpcErrorCodes"/> or the server's own.</summary>
    public int Code { get; }

    /// <summary>The error's free-form data, when it carried any.</summary>
    public JsonElement? ErrorData { get; }

    /// <summary>An error with its code, message and optional data.</summary>
    public JsonRpcException(int code, string message, JsonElement? data = null)
        : base(message)
    {
        Code = code;
        ErrorData = data;
    }
}

/// <summary>The error codes of JSON-RPC 2.0 and the Language Server Protocol, plus one for a connection that ended.</summary>
public static class JsonRpcErrorCodes
{
    /// <summary>The message was not JSON.</summary>
    public const int ParseError = -32700;

    /// <summary>The message was not a valid request.</summary>
    public const int InvalidRequest = -32600;

    /// <summary>The method has no handler.</summary>
    public const int MethodNotFound = -32601;

    /// <summary>The parameters did not read as what the method takes.</summary>
    public const int InvalidParams = -32602;

    /// <summary>The handler failed.</summary>
    public const int InternalError = -32603;

    /// <summary>A request came before the server was initialized.</summary>
    public const int ServerNotInitialized = -32002;

    /// <summary>The server failed for a reason it cannot name.</summary>
    public const int UnknownErrorCode = -32001;

    /// <summary>The request was valid but could not be carried out.</summary>
    public const int RequestFailed = -32803;

    /// <summary>The server cancelled the request.</summary>
    public const int ServerCancelled = -32802;

    /// <summary>The document changed before the request could be answered.</summary>
    public const int ContentModified = -32801;

    /// <summary>The client cancelled the request.</summary>
    public const int RequestCancelled = -32800;

    /// <summary>The connection ended or was disposed before the answer came; never sent on the wire.</summary>
    public const int ConnectionClosed = -32099;
}
