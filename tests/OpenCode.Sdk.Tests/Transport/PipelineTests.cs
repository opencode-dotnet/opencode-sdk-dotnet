using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Events.Support;
using OpenCode.Sdk.Tests.Support;
using OpenCode.Sdk.Tests.Transport.Support;

namespace OpenCode.Sdk.Tests.Transport;

public sealed class PipelineTests
{
    private static async Task ExecuteInfoAsync(Pipeline pipeline) =>
        _ = await pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None);

    private static async Task AssertLocationHeadersAbsentAsync(RecordedRequest request)
    {
        await Assert.That(request.Headers).DoesNotContainKey("x-opencode-directory");
        await Assert.That(request.Headers).DoesNotContainKey("x-opencode-workspace");
    }

    private static readonly Uri Endpoint = new("http://localhost:4096");
    private const string OperationId = "test.operation";

    /// <summary>
    /// The progress window the manual-clock tests run under: far beyond the hang guard, so only the
    /// test's clock can pass it, never the host's.
    /// </summary>
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(2);

    [Test]
    public async Task HttpHandler_Should_Carry_Every_Request_From_The_Construction_Snapshot()
    {
        await using var fallback = LoopbackHttpServer.Start(static _ => new LoopbackHttpResponse
        {
            StatusCode = HttpStatusCode.OK,
            Body = WireBodyData.InfoOk,
            ContentType = "application/json",
        });
        using var handler = new RecordingHttpHandler(static _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(WireBodyData.InfoOk),
        });
        using var replacement = new RecordingHttpHandler();
        var options = new OpenCodeClientOptions { Endpoint = fallback.Endpoint, HttpHandler = handler };
        using var client = new OpenCodeClient(options);
        _ = await client.Server.GetInfoAsync();
        options.HttpHandler = replacement;
        _ = await client.Server.GetInfoAsync();

        await Assert.That(handler.Requests.Select(static request => request.RequestUri!.AbsolutePath).ToArray())
            .IsEquivalentTo(["/api/info", "/api/info"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(replacement.Requests).IsEmpty();
        client.Dispose();
        await Assert.That(handler.IsDisposed).IsFalse();
    }

    [Test]
    public async Task HttpHandler_Should_Have_An_Infinite_Wrapper_Timer_And_An_Owned_Wrapper_Only()
    {
        using var handler = new RecordingHttpHandler();
        using var pipeline = CreateHandlerPipeline(handler);
        var transport = typeof(Pipeline).GetField("_transport", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pipeline);
        var wrapper = (HttpClient)typeof(TransportPolicy).GetField("_httpClient", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(transport)!;
        await Assert.That(wrapper.Timeout).IsEqualTo(Timeout.InfiniteTimeSpan);

        pipeline.Dispose();

        _ = await Assert.That(async () => _ = await wrapper.GetAsync(Endpoint)).Throws<ObjectDisposedException>();
        await Assert.That(handler.IsDisposed).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task HttpHandler_Should_Keep_The_Progress_Window_And_Caller_Cancellation(bool cancelCaller)
    {
        var time = new ManualTimeProvider();
        using var caller = new CancellationTokenSource();
        using var content = new BlockingContent();
        using var handler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        using var pipeline = CreateHandlerPipeline(handler, time);
        var execution = PipelineStreamTests.CaptureFailureAsync(async () => _ = await pipeline.ExecuteAsync(OperationId,
            HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, caller.Token));
        try
        {
            await Assert.That(handler.Requests.Count).IsEqualTo(1);
            await content.ReadStarted.WaitAsync(HangGuard.Bound);
            await Assert.That(time.ArmedIn(Window)).IsEqualTo(1);
            if (cancelCaller)
            {
                await caller.CancelOnWorkerAsync();
            }

            // Cancellation is already observed; expiry also settles a transport that dropped its token.
            time.Advance(Window);
            var failure = await execution.WaitAsync(HangGuard.Bound);
            if (cancelCaller)
            {
                await Assert.That(failure).IsTypeOf<OperationCanceledException>();
                await Assert.That(((OperationCanceledException)failure!).CancellationToken).IsEqualTo(caller.Token);
            }
            else
            {
                await Assert.That(failure).IsTypeOf<OpenCodeTransportException>();
                await Assert.That(failure!.Message).IsEqualTo("The opencode response body could not be read.");
                await Assert.That(caller.IsCancellationRequested).IsFalse();
            }

            await Assert.That(content.IsDisposed).IsTrue();
        }
        finally
        {
            await caller.CancelOnWorkerAsync();
            _ = await execution.WaitAsync(HangGuard.Bound);
        }
    }

    [Test]
    public async Task HttpHandler_Should_Carry_The_Event_Stream_And_Its_Reconnect()
    {
        var time = new ManualTimeProvider();
        var marker = WireBodyData.Frames(ScriptedEventServer.Connected);
        await using var fallback = LoopbackHttpServer.Start(_ => new LoopbackHttpResponse
        {
            StatusCode = HttpStatusCode.OK,
            ContentType = "text/event-stream",
            Body = marker,
        });
        using var handler = new RecordingHttpHandler(_ => ScriptedEventServer.StreamOf(marker, ends: true));
        using var pipeline = Pipeline.Create(new OpenCodeClientOptions { Endpoint = fallback.Endpoint, HttpHandler = handler }, time);
        var events = new EventsClient(pipeline);
        await using var subscription = events.SubscribeAsync().GetAsyncEnumerator();
        await Assert.That(await EventStreamSteps.PendingNext(subscription).WaitAsync(HangGuard.Bound)).IsTrue();
        await Assert.That(subscription.Current.Type).IsEqualTo("server.connected");
        var next = EventStreamSteps.PendingNext(subscription);
        var delay = TimeSpan.FromSeconds(1);
        await time.WaitForArmedAsync(delay, HangGuard.Bound);
        time.Advance(delay);
        await Assert.That(await next.WaitAsync(HangGuard.Bound)).IsTrue();
        await Assert.That(subscription.Current.Type).IsEqualTo("server.connected");
        await Assert.That(handler.Requests.Select(static request => request.RequestUri!.AbsolutePath).ToArray())
            .IsEquivalentTo(["/api/event", "/api/event"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        pipeline.Dispose();
        await Assert.That(handler.IsDisposed).IsFalse();
    }

#if NET
    [Test]
    public async Task HttpHandler_Should_Keep_The_Callers_Redirect_And_Pooling_Settings()
    {
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            PooledConnectionLifetime = TimeSpan.FromSeconds(17),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(19),
        };
        using var pipeline = CreateHandlerPipeline(handler);

        await Assert.That(pipeline.Connection.HttpHandler).IsSameReferenceAs(handler);
        await Assert.That(handler.AllowAutoRedirect).IsTrue();
        await Assert.That(handler.PooledConnectionLifetime).IsEqualTo(TimeSpan.FromSeconds(17));
        await Assert.That(handler.PooledConnectionIdleTimeout).IsEqualTo(TimeSpan.FromSeconds(19));
        await Assert.That((object?)handler.ConnectCallback).IsNull();
    }
#else
    [Test]
    public async Task HttpHandler_Should_Not_Configure_The_Downlevel_ServicePoint()
    {
        var endpoint = new Uri("http://caller-handler.invalid");
        var point = ServicePointManager.FindServicePoint(endpoint, WebRequest.DefaultWebProxy);
        point.ConnectionLimit = 7;
        point.ConnectionLeaseTimeout = 19_000;
        point.MaxIdleTime = 11_000;
        using var handler = new RecordingHttpHandler();
        using var pipeline = Pipeline.Create(new OpenCodeClientOptions { Endpoint = endpoint, HttpHandler = handler });

        await ExecuteInfoAsync(pipeline);

        await Assert.That(point.ConnectionLimit).IsEqualTo(7);
        await Assert.That(point.ConnectionLeaseTimeout).IsEqualTo(19_000);
        await Assert.That(point.MaxIdleTime).IsEqualTo(11_000);
    }
#endif

    private static Pipeline CreateHandlerPipeline(HttpMessageHandler handler, TimeProvider? time = null) =>
        Pipeline.Create(new OpenCodeClientOptions { Endpoint = Endpoint, HttpHandler = handler, NetworkTimeout = Window }, time);

    [Test]
    [Arguments("")]
    [Arguments(" ")]
    [Arguments("\t")]
    public async Task ExecuteAsync_Should_Refuse_A_Blank_Operation_Id(string operationId)
    {
        using var scenario = PipelineScenario.Responding();

        var exception = await Assert
            .That(async () => _ = await scenario.Pipeline.ExecuteAsync(operationId,
                HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None))
            .Throws<ArgumentException>();

        await Assert.That(exception!.ParamName).IsEqualTo(nameof(operationId));
        await Assert.That(scenario.Requests).IsEmpty();
    }

    [Test]
    public async Task ExecuteAsync_Should_Preserve_The_Endpoint_Path_Prefix()
    {
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);
        using var pipeline = CreatePipeline(httpClient, endpoint: new Uri("http://localhost:8080/opencode/"));

        _ = await pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None);

        await Assert.That(handler.Requests.Single().RequestUri).IsEqualTo(new Uri("http://localhost:8080/opencode/api/info"));
    }

    [Test]
    public async Task ExecuteAsync_Should_Decorate_The_Configured_Username()
    {
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);
        using var pipeline = CreatePipeline(httpClient, password: "secret", username: "admin");

        _ = await pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None);

        var expected = $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:secret"))}";
        await Assert.That(handler.Requests.Single().Authorization).IsEqualTo(expected);
    }

    [Test]
    public async Task Pipeline_Should_Snapshot_The_Options_At_Construction()
    {
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);
        var options = new OpenCodeClientOptions
        {
            Endpoint = Endpoint,
            Password = "secret",
        };
        using var pipeline = new Pipeline(httpClient, ownsHttpClient: false, options);
        options.Password = "changed";
        options.Endpoint = new Uri("http://other:1");

        _ = await pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None);

        var expected = $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:secret"))}";
        await Assert.That(handler.Requests.Single().Authorization).IsEqualTo(expected);
        await Assert.That(handler.Requests.Single().RequestUri).IsEqualTo(new Uri("http://localhost:4096/api/info"));
    }

    /// <summary>
    /// Only null means no credential, as in the pinned client, which sends any password it holds:
    /// a server configured with a whitespace password runs with exactly that one.
    /// </summary>
    [Test]
    [Arguments("")]
    [Arguments(" ")]
    [Arguments("\t")]
    public async Task ExecuteAsync_Should_Send_A_Blank_Explicit_Password_As_Written(string password)
    {
        using var scenario = PipelineScenario.Decorating(password: password);

        _ = await scenario.Pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None);

        var expected = $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password))}";
        await Assert.That(scenario.Requests.Single().Authorization).IsEqualTo(expected);
    }

    [Test]
    [Arguments("")]
    [Arguments(" ")]
    public async Task Pipeline_Should_Refuse_A_Blank_Username(string username)
    {
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);

        var exception = Assert.Throws<ArgumentException>(() =>
            _ = CreatePipeline(httpClient, password: "secret", username: username));

        await Assert.That(exception.Message).Contains("username");
    }

    [Test]
    public async Task Pipeline_Should_Refuse_A_Username_Containing_A_Colon()
    {
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);

        var exception = Assert.Throws<ArgumentException>(() =>
            _ = CreatePipeline(httpClient, password: "secret", username: "open:code"));

        await Assert.That(exception.Message).Contains("colon");
    }

    [Test]
    public async Task ExecuteAsync_Should_Let_The_Explicit_Password_Win_Over_A_Default_Authorization()
    {
        using var scenario = PipelineScenario.Decorating(password: "secret");
        scenario.HttpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "foreign-token");

        _ = await scenario.Pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None);

        var expected = $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:secret"))}";
        await Assert.That(scenario.Requests.Single().Authorization).IsEqualTo(expected);
    }

    [Test]
    public async Task ExecuteAsync_Should_Send_No_Location_Header_For_An_Empty_Selector()
    {
        using var scenario = PipelineScenario.Decorating(location: new LocationSelector());

        await ExecuteInfoAsync(scenario.Pipeline);

        await AssertLocationHeadersAbsentAsync(scenario.Requests.Single());
    }

    [Test]
    public async Task ExecuteAsync_Should_Escape_A_Directory_Whose_Name_Contains_A_Percent_Sequence()
    {
        using var scenario = PipelineScenario.Decorating(location: new LocationSelector
        {
            Directory = "/data/reports%20q3",
        });

        _ = await scenario.Pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None);

        // The server decodes this header, so an unescaped '%20' would arrive as a space and
        // silently address a different directory.
        await Assert.That(scenario.Requests.Single().Headers["x-opencode-directory"])
            .IsEqualTo("%2Fdata%2Freports%2520q3");
    }

    [Test]
    public async Task ExecuteAsync_Should_Send_A_Non_Ascii_Directory_As_Ascii()
    {
        using var scenario = PipelineScenario.Decorating(location: new LocationSelector
        {
            Directory = "/workspace/café",
        });

        _ = await scenario.Pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None);

        // Header values above Latin-1 are unsendable, so the escape is what keeps a
        // non-ASCII path on the wire at all.
        await Assert.That(scenario.Requests.Single().Headers["x-opencode-directory"])
            .IsEqualTo("%2Fworkspace%2Fcaf%C3%A9");
    }

    [Test]
    public async Task ExecuteAsync_Should_Snapshot_The_Ambient_Location_At_Construction()
    {
        var options = new OpenCodeClientOptions
        {
            Endpoint = Endpoint,
            Location = new LocationSelector { Directory = "/before" },
        };
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);
        using var pipeline = Pipeline.Create(httpClient, options);
        options.Location = new LocationSelector { Directory = "/after" };

        _ = await pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None);

        await Assert.That(handler.Requests.Single().Headers["x-opencode-directory"]).IsEqualTo("%2Fbefore");
    }

    [Test]
    public async Task ExecuteAsync_Should_Never_Touch_The_Client_Defaults()
    {
        using var scenario = PipelineScenario.Decorating(password: "secret");

        _ = await scenario.Pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None);

        await Assert.That(scenario.HttpClient.BaseAddress).IsNull();
        await Assert.That(scenario.HttpClient.DefaultRequestHeaders).IsEmpty();
    }

    [Test]
    public async Task ExecuteAsync_Should_Guard_The_Body_Arguments()
    {
        using var scenario = PipelineScenario.Responding();

        _ = await Assert
            .That(async () => _ = await scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Post, "/api/session", null!, TestBodyJsonContext.Default.TestBody,
                new RecordingResponseAdapter(), options: null, CancellationToken.None))
            .Throws<ArgumentNullException>();
        _ = await Assert
            .That(async () => _ = await scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Post, "/api/session", new TestBody { Value = "created" }, bodyTypeInfo: null!,
                new RecordingResponseAdapter(), options: null, CancellationToken.None))
            .Throws<ArgumentNullException>();
        await Assert.That(scenario.Requests).IsEmpty();
    }

    [Test]
    public async Task ExecuteAsync_Should_Guard_The_Route_On_The_Body_Path()
    {
        using var scenario = PipelineScenario.Responding();

        var exception = await Assert
            .That(async () => _ = await scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Post, "api/session", new TestBody { Value = "created" }, TestBodyJsonContext.Default.TestBody,
                new RecordingResponseAdapter(), options: null, CancellationToken.None))
            .Throws<ArgumentException>();

        await Assert.That(exception!.Message).Contains("Routes must start with '/'");
        await Assert.That(scenario.Requests).IsEmpty();
    }

    [Test]
    public async Task ExecuteAsync_Should_Buffer_The_Body_For_The_Adapter()
    {
        using var scenario = PipelineScenario.Responding(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"healthy\":true}"),
        });
        var adapter = new RecordingResponseAdapter();

        var response = await scenario.Pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", adapter, options: null, CancellationToken.None);

        await Assert.That(adapter.AdaptedStatus).IsEqualTo(200);
        await Assert.That(adapter.AdaptedRawBody).IsEqualTo("{\"healthy\":true}");
        await Assert.That(response.Status).IsEqualTo(200);
    }

    [Test]
    public async Task ExecuteAsync_Should_Wrap_Network_Failures_As_Transport_Failures()
    {
        using var scenario = PipelineScenario.Responding(static _ => throw new HttpRequestException("connection refused"));

        var exception = await Assert
            .That(async () => _ = await scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None))
            .Throws<OpenCodeTransportException>();

        await Assert.That(exception!.InnerException).IsTypeOf<HttpRequestException>();
    }

    [Test]
    public async Task ExecuteAsync_Should_Wrap_An_Invalid_Charset_As_A_Transport_Failure()
    {
        using var scenario = PipelineScenario.Responding(static _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent("{\"healthy\":true}"u8.ToArray()),
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "not-an-encoding" };
            return response;
        });

        var exception = await Assert
            .That(async () => _ = await scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None))
            .Throws<OpenCodeTransportException>();

        await Assert.That(exception!.InnerException).IsTypeOf<InvalidOperationException>();
    }

#if NET
    [Test]
    public async Task ExecuteAsync_Should_Wrap_An_Unsupported_Success_Charset_As_A_Transport_Failure()
    {
        using var scenario = PipelineScenario.Responding(static _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(WireBodyData.InfoOk)),
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-7" };
            return response;
        });

        var exception = await Assert
            .That(async () => _ = await scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None))
            .Throws<OpenCodeTransportException>();

        await Assert.That(exception!.InnerException).IsTypeOf<InvalidOperationException>();
        await Assert.That(exception.InnerException!.InnerException).IsTypeOf<NotSupportedException>();
    }

    [Test]
    public async Task ExecuteAsync_Should_Wrap_An_Unsupported_Error_Charset_As_A_Transport_Failure()
    {
        using var scenario = PipelineScenario.Responding(static _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(WireBodyData.UnauthorizedError)),
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-7" };
            return response;
        });

        var exception = await Assert
            .That(async () => _ = await scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None))
            .Throws<OpenCodeTransportException>();

        await Assert.That(exception!.InnerException).IsTypeOf<InvalidOperationException>();
        await Assert.That(exception.InnerException!.InnerException).IsTypeOf<NotSupportedException>();
    }
#endif

#if NET472
    [Test]
    public async Task ExecuteAsync_Should_Decode_A_Utf7_Success_Body_On_Net472()
    {
        var encoding = Encoding.GetEncoding("utf-7");
        using var scenario = PipelineScenario.Responding(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(encoding.GetBytes(WireBodyData.InfoOk)),
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-7" };
            return response;
        });
        var adapter = new RecordingResponseAdapter();

        _ = await scenario.Pipeline.ExecuteAsync(OperationId,
            HttpMethod.Get, "/api/info", adapter, options: null, CancellationToken.None);

        await Assert.That(adapter.AdaptedRawBody).IsEqualTo(WireBodyData.InfoOk);
    }

    [Test]
    public async Task ExecuteAsync_Should_Decode_A_Utf7_Error_Body_On_Net472()
    {
        var encoding = Encoding.GetEncoding("utf-7");
        using var scenario = PipelineScenario.Responding(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new ByteArrayContent(encoding.GetBytes(WireBodyData.UnauthorizedError)),
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-7" };
            return response;
        });
        var adapter = new RecordingResponseAdapter(static (status, rawBody) => new TestResponse
        {
            Status = status,
            IsError = true,
            RawBody = rawBody,
        });

        var response = await scenario.Pipeline.ExecuteAsync(OperationId,
            HttpMethod.Get, "/api/info", adapter, OpenCodeRequestOptions.NoThrow, CancellationToken.None);

        await Assert.That(response.RawBody).IsEqualTo(WireBodyData.UnauthorizedError);
    }
#endif

    [Test]
    public async Task ExecuteAsync_Should_Decode_A_Bom_Selected_Utf16_Success_Body()
    {
        var preamble = Encoding.Unicode.GetPreamble();
        var payload = Encoding.Unicode.GetBytes(WireBodyData.InfoOk);
        using var scenario = PipelineScenario.Responding(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([.. preamble, .. payload]),
        });
        var adapter = new RecordingResponseAdapter();

        _ = await scenario.Pipeline.ExecuteAsync(OperationId,
            HttpMethod.Get, "/api/info", adapter, options: null, CancellationToken.None);

        await Assert.That(adapter.AdaptedRawBody).IsEqualTo(WireBodyData.InfoOk);
    }

    [Test]
    public async Task ExecuteAsync_Should_Strip_A_Utf8_Bom_From_A_Success_Body()
    {
        var body = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(WireBodyData.InfoOk)).ToArray();
        using var scenario = PipelineScenario.Responding(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(body),
        });
        var adapter = new RecordingResponseAdapter();

        _ = await scenario.Pipeline.ExecuteAsync(OperationId,
            HttpMethod.Get, "/api/info", adapter, options: null, CancellationToken.None);

        await Assert.That(adapter.AdaptedRawBody).IsEqualTo(WireBodyData.InfoOk);
    }

    [Test]
    [Arguments("utf-8")]
    [Arguments("\"utf-8\"")]
    public async Task ExecuteAsync_Should_Decode_A_Declared_Utf8_Success_Body(string charset)
    {
        using var scenario = PipelineScenario.Responding(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(WireBodyData.InfoOk)),
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = charset };
            return response;
        });
        var adapter = new RecordingResponseAdapter();

        _ = await scenario.Pipeline.ExecuteAsync(OperationId,
            HttpMethod.Get, "/api/info", adapter, options: null, CancellationToken.None);

        await Assert.That(adapter.AdaptedRawBody).IsEqualTo(WireBodyData.InfoOk);
    }

    [Test]
    public async Task ExecuteAsync_Should_Decode_A_Quoted_Utf8_Error_Body()
    {
        using var scenario = PipelineScenario.Responding(static _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(WireBodyData.UnauthorizedError)),
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "\"utf-8\"" };
            return response;
        });
        var adapter = new RecordingResponseAdapter(static (status, rawBody) => new TestResponse
        {
            Status = status,
            IsError = true,
            RawBody = rawBody,
        });

        var response = await scenario.Pipeline.ExecuteAsync(OperationId,
            HttpMethod.Get, "/api/info", adapter, OpenCodeRequestOptions.NoThrow, CancellationToken.None);

        await Assert.That(response.RawBody).IsEqualTo(WireBodyData.UnauthorizedError);
    }

    [Test]
    public async Task ExecuteAsync_Should_Preserve_Replacement_Decoding_For_Malformed_Utf8()
    {
        using var scenario = PipelineScenario.Responding(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(WireBodyData.InfoWithMalformedUtf8UnknownField()),
        });

        var response = await scenario.Pipeline.ExecuteAsync(OperationId,
            HttpMethod.Get, "/api/info", ServerInfoResponseAdapter.Instance, options: null, CancellationToken.None);

        await Assert.That(response.Status).IsEqualTo(200);
    }

    [Test]
    public async Task ExecuteAsync_Should_Wrap_A_Disposal_Race_On_Send_As_A_Transport_Failure()
    {
        using var scenario = PipelineScenario.Responding(static _ => throw new ObjectDisposedException(nameof(HttpClient)));

        var exception = await Assert
            .That(async () => _ = await scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None))
            .Throws<OpenCodeTransportException>();

        await Assert.That(exception!.InnerException).IsTypeOf<ObjectDisposedException>();
    }

    [Test]
    public async Task ExecuteAsync_Should_Refuse_An_Undefined_Error_Behavior_Before_Sending()
    {
        using var scenario = PipelineScenario.Responding();
        var options = new OpenCodeRequestOptions { ErrorBehavior = (ErrorBehavior)2 };

        _ = await Assert
            .That(async () => _ = await scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options, CancellationToken.None))
            .Throws<ArgumentOutOfRangeException>();

        await Assert.That(scenario.Requests).IsEmpty();
    }

    [Test]
    public async Task ExecuteAsync_Should_Preserve_The_Caller_Token_During_Send_Cancellation()
    {
        using var caller = new CancellationTokenSource();
        using var source = new GatedStream([0x41], chunkCount: 1);
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);
        using var pipeline = CreatePipeline(httpClient);

        async Task CancelAtReadAsync()
        {
            try
            {
                await source.WaitForReadAsync(HangGuard.Bound);
            }
            finally
            {
                await caller.CancelOnWorkerAsync();
            }
        }

        var canceling = CancelAtReadAsync();
        OperationCanceledException? canceled = null;
        try
        {
            _ = await pipeline.ExecuteAsync(OperationId, HttpMethod.Post, "/api/experimental/fs/write?path=a.bin",
                source, new RecordingResponseAdapter(), options: null, caller.Token);
        }
        catch (OperationCanceledException exception)
        {
            canceled = exception;
        }
        finally
        {
            await canceling;
        }

        await Assert.That(canceled).IsNotNull();
        await Assert.That(canceled!.CancellationToken).IsEqualTo(caller.Token);
        await Assert.That(canceled.InnerException).IsNotNull();
        await Assert.That(source.CanRead).IsTrue();
        await Assert.That(handler.Requests).IsEmpty();
    }

    [Test]
    public async Task ExecuteAsync_Should_Wrap_A_Timeout_During_The_Body_Read_As_A_Transport_Failure()
    {
        using var scenario = PipelineScenario.Responding(static _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new TimeoutContent(),
        });

        var exception = await Assert
            .That(async () => _ = await scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None))
            .Throws<OpenCodeTransportException>();

        await Assert.That(exception!.InnerException).IsTypeOf<TaskCanceledException>();
    }

    [Test]
    public async Task ExecuteAsync_Should_Fail_A_Stalled_Error_Body_At_The_Progress_Window_Under_NoThrow()
    {
        using var caller = new CancellationTokenSource();
        using var content = new BlockingContent();
        using var scenario = CreateStalledScenario(content, HttpStatusCode.Unauthorized, out var time);

        var execution = scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Get,
                "/api/info",
                new RecordingResponseAdapter(),
                OpenCodeRequestOptions.NoThrow,
                caller.Token);
        await content.ReadStarted.WaitAsync(HangGuard.Bound);
        await time.WaitForTimerAsync(HangGuard.Bound);
        time.Advance(Window);

        _ = await Assert.That(execution.WaitAsync(HangGuard.Bound)).Throws<OpenCodeTransportException>();

        await Assert.That(caller.IsCancellationRequested).IsFalse();
        await content.ReadCompleted.WaitAsync(HangGuard.Bound);
        await Assert.That(content.IsDisposed).IsTrue();
    }

    [Test]
    [NotInParallel]
    public async Task ExecuteAsync_Should_Classify_A_Fault_The_Interruption_Caused_As_Caller_Cancellation()
    {
        using var callerCancellation = new CancellationTokenSource();
        using var content = new InterruptedBufferingContent();
        using var scenario = PipelineScenario.Responding(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = content,
        });

        var execution = scenario.Pipeline.ExecuteAsync(OperationId,
            HttpMethod.Get,
            "/api/info",
            new RecordingResponseAdapter(),
            options: null,
            callerCancellation.Token);
        await content.ReadStarted.WaitAsync(TimeSpan.FromSeconds(5));
        await callerCancellation.CancelOnWorkerAsync();

        OperationCanceledException? cancellation = null;
        try
        {
            _ = await execution.WaitAsync(HangGuard.Bound);
        }
        catch (OperationCanceledException exception)
        {
            cancellation = exception;
        }

        await Assert.That(cancellation).IsNotNull();
#if NET
        // The BCL's own read-stream path surfaces the torn-down buffer's fault, and the
        // interruption classifies it. Downlevel, the polyfilled overload races the read against
        // the token and its cancellation wins first, so the fault never surfaces there.
        await Assert.That(cancellation!.InnerException).IsTypeOf<ArgumentNullException>();
#endif
        await content.ReadCompleted.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.That(content.IsDisposed).IsTrue();
    }

    [Test]
    public async Task ExecuteAsync_Should_Classify_A_Fault_The_Interruption_Caused_As_A_Transport_Failure_At_The_Progress_Window()
    {
        using var caller = new CancellationTokenSource();
        using var content = new InterruptedBufferingContent();
        using var scenario = CreateStalledScenario(content, HttpStatusCode.OK, out var time);

        var execution = scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Get,
                "/api/info",
                new RecordingResponseAdapter(),
                options: null,
                caller.Token);
        await content.ReadStarted.WaitAsync(HangGuard.Bound);
        await time.WaitForTimerAsync(HangGuard.Bound);
        time.Advance(Window);

        var failure = await Assert.That(execution.WaitAsync(HangGuard.Bound)).Throws<OpenCodeTransportException>();

        await Assert.That(caller.IsCancellationRequested).IsFalse();
        await Assert.That(failure!.InnerException).IsNotNull();
#if NET
        await Assert.That(failure.InnerException).IsTypeOf<ArgumentNullException>();
#endif
        await content.ReadCompleted.WaitAsync(HangGuard.Bound);
        await Assert.That(content.IsDisposed).IsTrue();
    }

    [Test]
    public Task ExecuteAsync_Should_Report_Client_Disposal_While_Awaiting_Headers() =>
        AssertDisposalWhileAwaitingHeadersAsync(ownsHttpClient: true, cancelCaller: false);

    [Test]
    public Task ExecuteAsync_Should_Report_Client_Disposal_While_Awaiting_Headers_With_An_Unowned_HttpClient() =>
        AssertDisposalWhileAwaitingHeadersAsync(ownsHttpClient: false, cancelCaller: false);

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public Task ExecuteAsync_Should_Prefer_Caller_Cancellation_Over_Client_Disposal_While_Awaiting_Headers(bool ownsHttpClient) =>
        AssertDisposalWhileAwaitingHeadersAsync(ownsHttpClient, cancelCaller: true);

    private static async Task AssertDisposalWhileAwaitingHeadersAsync(bool ownsHttpClient, bool cancelCaller)
    {
        using var listener = new HeldHeadersListener();
        using var caller = new CancellationTokenSource();
        using var httpClient = new HttpClient();
        using var pipeline = CreatePipeline(httpClient, ownsHttpClient, listener.Endpoint);

        var execution = PipelineStreamTests.CaptureFailureAsync(() => pipeline.ExecuteAsync(
            OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, caller.Token));
        try
        {
            using var peer = await listener.AcceptAsync().WaitAsync(HangGuard.Bound);
            var request = new byte[4096];
            var read = await peer.GetStream().ReadAsync(request.AsMemory()).AsTask().WaitAsync(HangGuard.Bound);
            await Assert.That(read).IsGreaterThan(0);
            if (cancelCaller)
            {
                await caller.CancelOnWorkerAsync();
            }

            pipeline.Dispose();
            var failure = await execution.WaitAsync(HangGuard.Bound);
            await PipelineStreamTests.AssertInterruptionAsync(failure, cancelCaller, caller.Token);

            if (!ownsHttpClient)
            {
                await using var server = LoopbackHttpServer.Start(static _ => new LoopbackHttpResponse { StatusCode = HttpStatusCode.OK });
                using var response = await httpClient.GetAsync(server.Endpoint).WaitAsync(HangGuard.Bound);
                await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            }
        }
        finally
        {
            await caller.CancelOnWorkerAsync();
            _ = await execution.WaitAsync(HangGuard.Bound);
        }
    }

    [Test]
    public async Task ExecuteAsync_Should_Refuse_After_Dispose()
    {
        using var scenario = PipelineScenario.Responding();
        scenario.Pipeline.Dispose();

        _ = await Assert
            .That(async () => _ = await scenario.Pipeline.ExecuteAsync(OperationId,
                HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None))
            .Throws<ObjectDisposedException>();
    }

    [Test]
    public async Task ExecuteAsync_Should_Report_A_Route_Without_A_Leading_Slash_Before_A_Null_Adapter()
    {
        using var scenario = PipelineScenario.Responding();

        // The internal seam admits a null adapter; generated callers always supply one.
        var execution = scenario.Pipeline.ExecuteAsync<TestResponse>(OperationId,
            HttpMethod.Get, "x", null!, options: null, CancellationToken.None);
        var exception = await Assert.That(execution).Throws<ArgumentException>();

        await RouteRefusal.AssertAsync(exception, "Routes must start with '/'.", "route");
    }

    [Test]
    public async Task Create_Should_Refuse_An_Injected_Client_Without_An_Endpoint()
    {
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);

        var exception = Assert.Throws<ArgumentException>(() => _ = Pipeline.Create(
            httpClient,
            new OpenCodeClientOptions()));

        await Assert.That(exception.Message).Contains("Endpoint");
    }

    [Test]
    public async Task Create_Should_Refuse_A_Missing_Endpoint_On_The_Owned_Path()
    {
        var exception = Assert.Throws<ArgumentException>(() => _ = Pipeline.Create(new OpenCodeClientOptions()));

        await Assert.That(exception.Message).Contains("Endpoint");
    }

    [Test]
    public async Task UserAgent_Should_Match_The_Assembly_Informational_Version()
    {
        var informational = typeof(Pipeline).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        var product = UserAgentPolicy.Resolve().ToString();

        await Assert.That(informational).IsNotNull();
        await Assert.That(product).IsEqualTo($"OpenCode.Sdk/{informational!.Split('+')[0]}");
    }

    private static PipelineScenario CreateStalledScenario(HttpContent content, HttpStatusCode status, out ManualTimeProvider time)
    {
        time = new ManualTimeProvider();
        return PipelineScenario.Responding(_ => new HttpResponseMessage(status)
        {
            Content = content,
        }, networkTimeout: Window, time: time);
    }

    private static Pipeline CreatePipeline(
        HttpClient httpClient,
        bool ownsHttpClient = false,
        Uri? endpoint = null,
        string? password = null,
        string? username = null,
        LocationSelector? location = null,
        TimeSpan? networkTimeout = null,
        TimeProvider? time = null) =>
        PipelineFactory.Create(httpClient, ownsHttpClient, endpoint, password, username, location, networkTimeout: networkTimeout, time: time);
}
