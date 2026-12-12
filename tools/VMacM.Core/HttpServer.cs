// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VMacM
{
    public sealed class HttpRequest
    {
        public string Method, Path;
        public Dictionary<string, string> Query = new Dictionary<string, string>();
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] Body = new byte[0];
        /// <summary>Whether it came through the named pipe, which Windows lets only the allowed accounts open.</summary>
        public bool ThroughPipe;

        public string Header(string name) => Headers.TryGetValue(name, out string v) ? v : null;

        /// <summary>The body as JSON; an empty body is an empty object.</summary>
        public Dictionary<string, object> Json()
        {
            if (Body.Length == 0)
                return new Dictionary<string, object>();
            try
            {
                return VMacM.Json.Parse(Encoding.UTF8.GetString(Body)) ?? new Dictionary<string, object>();
            }
            catch (ArgumentException e)
            {
                throw new HttpError(400, "The request's body is no JSON: " + e.Message);
            }
            catch (InvalidOperationException)
            {
                // JSON, but a text, a number or a list where an object belongs.
                throw new HttpError(400, "The request's body is no JSON object: send {\"name\": value, ...}.");
            }
        }

        public bool Flag(string name) => Query.TryGetValue(name, out string v) && (v == "" || v == "1" || v == "true" || v == "yes");
    }

    public sealed class HttpResponse
    {
        public int Status = 200;
        public string ContentType = "application/json; charset=utf-8";
        public byte[] Body = new byte[0];
        /// <summary>A body that is written piece by piece, as it comes about: a log that grows. The first argument sends a piece.</summary>
        public Action<Action<byte[], int>, CancellationToken> Stream;

        public static HttpResponse Json(object value, int status = 200) =>
            new HttpResponse { Status = status, Body = Encoding.UTF8.GetBytes(VMacM.Json.Write(value) + "\n") };

        public static HttpResponse Text(string text, int status = 200) =>
            new HttpResponse { Status = status, ContentType = "text/plain; charset=utf-8", Body = Encoding.UTF8.GetBytes(text) };
    }

    /// <summary>An answer that says what is wrong with a request.</summary>
    public sealed class HttpError : Exception
    {
        public int Status { get; }
        public HttpError(int status, string message) : base(message) { Status = status; }
    }

    /// <summary>
    /// A small HTTP/1.1 server for vMac-M's control plane, over a named pipe and a TCP port: one
    /// request for each connection, bodies with a Content-Length, and answers of a known length
    /// or in chunks for logs that are followed.
    /// </summary>
    public sealed class HttpServer : IDisposable
    {
        const int MaxHeader = 64 * 1024;
        const int MaxBody = 32 * 1024 * 1024;

        readonly Func<HttpRequest, CancellationToken, HttpResponse> handler;
        readonly CancellationTokenSource stopping = new CancellationTokenSource();
        readonly List<TcpListener> listeners = new List<TcpListener>();
        readonly List<Task> loops = new List<Task>();

        public HttpServer(Func<HttpRequest, CancellationToken, HttpResponse> handler) { this.handler = handler; }

        public void ListenTcp(IPAddress address, int port)
        {
            var listener = new TcpListener(address, port);
            listener.Start();
            listeners.Add(listener);
            loops.Add(Task.Run(async () =>
            {
                while (!stopping.IsCancellationRequested)
                {
                    TcpClient client;
                    try
                    {
                        client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is ObjectDisposedException || e is SocketException || e is InvalidOperationException)
                    {
                        break;
                    }
                    client.NoDelay = true;
                    // A client that sends no request, or takes none of the answer, does not hold its connection for good.
                    client.ReceiveTimeout = 30000;
                    client.SendTimeout = 120000;
                    _ = Task.Run(() =>
                    {
                        using (client)
                            Serve(client.GetStream(), false, () =>
                            {
                                // Readable with nothing to read: the other end closed.
                                try
                                {
                                    return !(client.Client.Poll(0, SelectMode.SelectRead) && client.Client.Available == 0);
                                }
                                catch (Exception e) when (e is SocketException || e is ObjectDisposedException)
                                {
                                    return false;
                                }
                            });
                    });
                }
            }));
        }

        public void ListenPipe(string name, PipeSecurity security)
        {
            loops.Add(Task.Run(() =>
            {
                while (!stopping.IsCancellationRequested)
                {
                    NamedPipeServerStream pipe;
                    try
                    {
                        pipe = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 64 * 1024, 64 * 1024, security);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        Log.Warn($"control plane: the pipe {name} cannot be made: {e.Message}");
                        if (stopping.Token.WaitHandle.WaitOne(5000))
                            break;
                        continue;
                    }
                    try
                    {
                        pipe.WaitForConnectionAsync(stopping.Token).Wait();
                    }
                    catch (Exception e) when (e is AggregateException || e is OperationCanceledException || e is IOException)
                    {
                        pipe.Dispose();
                        if (stopping.IsCancellationRequested)
                            break;
                        continue;
                    }
                    _ = Task.Run(() =>
                    {
                        using (pipe)
                        {
                            // A pipe says that its client left only to a read, a write or a look into it.
                            Serve(pipe, true, () =>
                            {
                                try
                                {
                                    return PeekNamedPipe(pipe.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, out _, IntPtr.Zero);
                                }
                                catch (ObjectDisposedException)
                                {
                                    return false;
                                }
                            });
                            try
                            {
                                pipe.WaitForPipeDrain();
                            }
                            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is InvalidOperationException)
                            {
                            }
                        }
                    });
                }
            }));
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern bool PeekNamedPipe(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, IntPtr buffer, int size, IntPtr read, out int available, IntPtr left);

        static string Reason(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 201: return "Created";
                case 202: return "Accepted";
                case 204: return "No Content";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 409: return "Conflict";
                case 413: return "Payload Too Large";
                default: return status >= 500 ? "Internal Server Error" : "Error";
            }
        }

        void Serve(Stream stream, bool pipe, Func<bool> connected)
        {
            HttpResponse response;
            try
            {
                HttpRequest request = Read(stream);
                if (request == null)
                    return;
                request.ThroughPipe = pipe;
                try
                {
                    response = handler(request, stopping.Token);
                }
                catch (HttpError e)
                {
                    response = HttpResponse.Json(new Dictionary<string, object> { ["error"] = e.Message }, e.Status);
                }
                catch (VMacException e)
                {
                    response = HttpResponse.Json(new Dictionary<string, object> { ["error"] = e.Message }, 409);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    Log.Error($"control plane: {request.Method} {request.Path}", e);
                    response = HttpResponse.Json(new Dictionary<string, object> { ["error"] = e.Message }, 500);
                }
            }
            catch (HttpError e)
            {
                response = HttpResponse.Json(new Dictionary<string, object> { ["error"] = e.Message }, e.Status);
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException)
            {
                return; // the client went away
            }
            try
            {
                Write(stream, response, connected);
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException || e is OperationCanceledException)
            {
            }
        }

        static HttpRequest Read(Stream stream)
        {
            var head = new MemoryStream();
            var one = new byte[1];
            int matched = 0;
            // The header, byte by byte up to its empty line: what follows belongs to the body.
            while (matched < 4)
            {
                int n = stream.Read(one, 0, 1);
                if (n <= 0)
                    return null;
                head.WriteByte(one[0]);
                matched = one[0] == "\r\n\r\n"[matched] ? matched + 1 : one[0] == '\r' ? 1 : 0;
                if (head.Length > MaxHeader)
                    throw new HttpError(400, "The request's header is too long.");
            }
            string[] lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            string[] first = lines.Length > 0 ? lines[0].Split(' ') : new string[0];
            if (first.Length < 2)
                throw new HttpError(400, "This is no HTTP request.");
            var request = new HttpRequest { Method = first[0].ToUpperInvariant() };
            string target = first[1];
            int q = target.IndexOf('?');
            request.Path = Uri.UnescapeDataString(q >= 0 ? target.Substring(0, q) : target);
            if (q >= 0)
            {
                foreach (string pair in target.Substring(q + 1).Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = pair.IndexOf('=');
                    string key = Uri.UnescapeDataString((eq >= 0 ? pair.Substring(0, eq) : pair).Replace('+', ' '));
                    request.Query[key] = eq >= 0 ? Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' ')) : "";
                }
            }
            foreach (string line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                if (colon > 0)
                    request.Headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
            }
            if (request.Header("Transfer-Encoding") != null)
                throw new HttpError(400, "Send the body with a Content-Length, not in chunks.");
            if (request.Header("Content-Length") is string lengthText)
            {
                if (!long.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out long length))
                    throw new HttpError(lengthText.Trim().All(char.IsDigit) && lengthText.Trim().Length > 0 ? 413 : 400,
                        lengthText.Trim().All(char.IsDigit) && lengthText.Trim().Length > 0 ? "The request's body is larger than 32 MB." : "The Content-Length is no number.");
                if (length > MaxBody)
                    throw new HttpError(413, "The request's body is larger than 32 MB.");
                // A client that waits for a go-ahead before it sends its body (curl does for a larger one) gets it.
                if ((request.Header("Expect") ?? "").IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0 && length > 0)
                {
                    byte[] go = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    stream.Write(go, 0, go.Length);
                    stream.Flush();
                }
                request.Body = new byte[length];
                int got = 0;
                while (got < length)
                {
                    int n = stream.Read(request.Body, got, (int)length - got);
                    if (n <= 0)
                        throw new IOException("the body is cut short");
                    got += n;
                }
            }
            return request;
        }

        void Write(Stream stream, HttpResponse r, Func<bool> connected)
        {
            var head = new StringBuilder();
            head.Append("HTTP/1.1 ").Append(r.Status.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(Reason(r.Status)).Append("\r\n");
            head.Append("Content-Type: ").Append(r.ContentType).Append("\r\n");
            head.Append("Cache-Control: no-store\r\nConnection: close\r\nServer: vMac-M\r\n");
            if (r.Status == 401)
                head.Append("WWW-Authenticate: Bearer\r\n");
            if (r.Stream == null)
            {
                head.Append("Content-Length: ").Append(r.Body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n\r\n");
                byte[] h = Encoding.ASCII.GetBytes(head.ToString());
                stream.Write(h, 0, h.Length);
                stream.Write(r.Body, 0, r.Body.Length);
                stream.Flush();
                return;
            }
            head.Append("Transfer-Encoding: chunked\r\n\r\n");
            byte[] start = Encoding.ASCII.GetBytes(head.ToString());
            stream.Write(start, 0, start.Length);
            stream.Flush();
            var gate = new object();
            // Once the client has left, what makes the answer hears of it and stops: a command for it ends, a log is followed no more.
            using (var gone = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token))
            // A followed log may have nothing to send for a long time: a look every two seconds finds a client that left meanwhile.
            using (new Timer(_ =>
            {
                try
                {
                    if (!connected())
                        gone.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }, null, 2000, 2000))
            {
                r.Stream((bytes, count) =>
                {
                    if (count <= 0 || gone.IsCancellationRequested)
                        return;
                    lock (gate)
                    {
                        try
                        {
                            byte[] size = Encoding.ASCII.GetBytes(count.ToString("x", CultureInfo.InvariantCulture) + "\r\n");
                            stream.Write(size, 0, size.Length);
                            stream.Write(bytes, 0, count);
                            stream.Write(new byte[] { 13, 10 }, 0, 2);
                            stream.Flush();
                        }
                        catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException || e is InvalidOperationException)
                        {
                            gone.Cancel();
                        }
                    }
                }, gone.Token);
                if (gone.IsCancellationRequested && !stopping.IsCancellationRequested)
                    return;
            }
            byte[] end = Encoding.ASCII.GetBytes("0\r\n\r\n");
            stream.Write(end, 0, end.Length);
            stream.Flush();
        }

        public void Dispose()
        {
            stopping.Cancel();
            foreach (TcpListener l in listeners)
            {
                try
                {
                    l.Stop();
                }
                catch (SocketException)
                {
                }
            }
            try
            {
                Task.WaitAll(loops.ToArray(), 3000);
            }
            catch (AggregateException)
            {
            }
        }
    }

    /// <summary>A client for the control plane's named pipe: one request, its answer.</summary>
    public static class HttpPipeClient
    {
        public sealed class Answer
        {
            public int Status;
            public string ContentType = "";
            public byte[] Body = new byte[0];
            public string Text => Encoding.UTF8.GetString(Body);
        }

        /// <summary>
        /// Sends a request through the pipe @pipe. A body that comes in chunks, a log that is
        /// followed, goes to @onChunk as it arrives.
        /// </summary>
        public static Answer Send(string pipe, string method, string path, byte[] body = null, Action<byte[], int> onChunk = null, int connectMs = 3000,
            CancellationToken cancel = default)
        {
            using (var stream = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                try
                {
                    stream.Connect(connectMs);
                }
                catch (TimeoutException)
                {
                    throw new VMacException("vMac-M's control plane does not answer on its pipe: the service is not running, or the control plane is off " +
                                            "(vmacmsrvctl api status).");
                }
                catch (UnauthorizedAccessException)
                {
                    throw new VMacException("Windows does not let this account open the control plane's pipe: the account that turned it on and administrators may.");
                }
                using (cancel.Register(() => stream.Dispose()))
                {
                    var head = new StringBuilder();
                    head.Append(method).Append(' ').Append(path).Append(" HTTP/1.1\r\nHost: vmac-m\r\nConnection: close\r\n");
                    if (body != null)
                        head.Append("Content-Type: application/json\r\nContent-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                    head.Append("\r\n");
                    byte[] h = Encoding.ASCII.GetBytes(head.ToString());
                    stream.Write(h, 0, h.Length);
                    if (body != null)
                        stream.Write(body, 0, body.Length);
                    stream.Flush();
                    return ReadAnswer(stream, onChunk);
                }
            }
        }

        static string ReadLine(Stream s)
        {
            var sb = new StringBuilder();
            var one = new byte[1];
            while (true)
            {
                if (s.Read(one, 0, 1) <= 0)
                    return sb.Length > 0 ? sb.ToString() : null;
                if (one[0] == '\n')
                    return sb.ToString().TrimEnd('\r');
                sb.Append((char)one[0]);
            }
        }

        static void ReadExact(Stream s, byte[] buffer, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buffer, got, count - got);
                if (n <= 0)
                    throw new IOException("the answer is cut short");
                got += n;
            }
        }

        static Answer ReadAnswer(Stream s, Action<byte[], int> onChunk)
        {
            string status = ReadLine(s) ?? throw new VMacException("vMac-M's control plane closed the connection without an answer.");
            string[] parts = status.Split(' ');
            var a = new Answer { Status = parts.Length > 1 && int.TryParse(parts[1], out int code) ? code : 0 };
            long length = -1;
            bool chunked = false;
            for (string line = ReadLine(s); !string.IsNullOrEmpty(line); line = ReadLine(s))
            {
                int colon = line.IndexOf(':');
                if (colon < 0)
                    continue;
                string name = line.Substring(0, colon).Trim().ToLowerInvariant(), value = line.Substring(colon + 1).Trim();
                if (name == "content-length")
                    long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out length);
                else if (name == "transfer-encoding")
                    chunked = value.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0;
                else if (name == "content-type")
                    a.ContentType = value;
            }
            var body = new MemoryStream();
            if (chunked)
            {
                while (true)
                {
                    string sizeLine = ReadLine(s);
                    if (sizeLine == null || !int.TryParse(sizeLine.Split(';')[0].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int size) || size == 0)
                        break;
                    var chunk = new byte[size];
                    ReadExact(s, chunk, size);
                    ReadLine(s);
                    if (onChunk != null)
                        onChunk(chunk, size);
                    else
                        body.Write(chunk, 0, size);
                }
            }
            else if (length > 0)
            {
                var all = new byte[length];
                ReadExact(s, all, (int)length);
                body.Write(all, 0, all.Length);
            }
            a.Body = body.ToArray();
            return a;
        }
    }
}
