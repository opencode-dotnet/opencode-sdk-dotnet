using System.Net;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Common.Support;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Sessions;

public static class SessionsDeclaredErrors
{
    private static readonly DeclaredErrorDoor GetDoor = new(
        nameof(SessionClient.GetAsync),
        "session.get",
        "get",
        "/api/session/{sessionID}",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_9").GetAsync(options),
        RequestPath: "/api/session/ses_9");

    private static readonly DeclaredErrorDoor GetPermissionDoor = new(
        nameof(SessionClient.GetPermissionAsync),
        "session.permission.get",
        "get",
        "/api/session/{sessionID}/permission/{requestID}",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").GetPermissionAsync("req_9", options),
        RequestPath: "/api/session/ses_100/permission/req_9");

    private static readonly DeclaredErrorDoor ListMessagesDoor = new(
        nameof(SessionClient.ListMessagesAsync),
        "session.message.list",
        "get",
        "/api/session/{sessionID}/message",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_9").ListMessagesAsync(requestOptions: options),
        RequestPath: "/api/session/ses_9/message");

    private static readonly DeclaredErrorDoor GetDiffFromMsg9Door = new(
        nameof(SessionClient.GetDiffAsync),
        "session.diff",
        "get",
        "/api/session/{sessionID}/diff",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100")
            .GetDiffAsync(new SessionDiffRequest { From = "msg_9" }, options),
        RequestPath: "/api/session/ses_100/diff");

    private static readonly DeclaredErrorDoor GenerateTextDoor = new(
        nameof(SessionClient.GenerateTextAsync),
        "session.generate",
        "post",
        "/api/session/{sessionID}/generate",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_9").GenerateTextAsync(
            new SessionGenerateRequest { Prompt = "Summarize the session", }, options),
        RequestPath: "/api/session/ses_9/generate");

    private static readonly DeclaredErrorDoor PromptDoor = new(
        nameof(SessionClient.PromptAsync),
        "session.prompt",
        "post",
        "/api/session/{sessionID}/prompt",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_9").PromptAsync(
            new SessionPromptRequest { Text = "Use the skill", }, options),
        RequestPath: "/api/session/ses_9/prompt");

    private static readonly DeclaredErrorDoor GetDiffDefaultDoor = new(
        nameof(SessionClient.GetDiffAsync),
        "session.diff",
        "get",
        "/api/session/{sessionID}/diff",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").GetDiffAsync(requestOptions: options),
        RequestPath: "/api/session/ses_100/diff");

    private static readonly DeclaredErrorDoor GetContextSes9Door = new(
        nameof(SessionClient.GetContextAsync),
        "session.context",
        "get",
        "/api/session/{sessionID}/context",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_9").GetContextAsync(options),
        RequestPath: "/api/session/ses_9/context");

    private static readonly DeclaredErrorDoor GetContextSes100Door = new(
        nameof(SessionClient.GetContextAsync),
        "session.context",
        "get",
        "/api/session/{sessionID}/context",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").GetContextAsync(options),
        RequestPath: "/api/session/ses_100/context");

    private static readonly DeclaredErrorDoor ListFormsSes9Door = new(
        nameof(SessionClient.ListFormsAsync),
        "session.form.list",
        "get",
        "/api/session/{sessionID}/form",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_9").ListFormsAsync(options),
        RequestPath: "/api/session/ses_9/form");

    private static readonly DeclaredErrorDoor ListFormsSes100Door = new(
        nameof(SessionClient.ListFormsAsync),
        "session.form.list",
        "get",
        "/api/session/{sessionID}/form",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").ListFormsAsync(options),
        RequestPath: "/api/session/ses_100/form");

    private static readonly DeclaredErrorDoor ListInboxSes9Door = new(
        nameof(SessionClient.ListInboxAsync),
        "session.inbox.list",
        "get",
        "/api/session/{sessionID}/inbox",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_9").ListInboxAsync(options),
        RequestPath: "/api/session/ses_9/inbox");

    private static readonly DeclaredErrorDoor ListInboxSes100Door = new(
        nameof(SessionClient.ListInboxAsync),
        "session.inbox.list",
        "get",
        "/api/session/{sessionID}/inbox",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").ListInboxAsync(options),
        RequestPath: "/api/session/ses_100/inbox");

    private static readonly DeclaredErrorDoor ListSessionInstructionsEntriesSes9Door = new(
        nameof(ExperimentalClient.ListSessionInstructionsEntriesAsync),
        "experimental.session.instructions.entry.list",
        "get",
        "/api/experimental/session/{sessionID}/instructions/entries",
        static async (client, options) => await client.Experimental.ListSessionInstructionsEntriesAsync("ses_9", options),
        RequestPath: "/api/experimental/session/ses_9/instructions/entries");

    private static readonly DeclaredErrorDoor ListSessionInstructionsEntriesSes100Door = new(
        nameof(ExperimentalClient.ListSessionInstructionsEntriesAsync),
        "experimental.session.instructions.entry.list",
        "get",
        "/api/experimental/session/{sessionID}/instructions/entries",
        static async (client, options) => await client.Experimental.ListSessionInstructionsEntriesAsync("ses_100", options),
        RequestPath: "/api/experimental/session/ses_100/instructions/entries");

    private static readonly DeclaredErrorDoor ListRequestsSes9Door = new(
        nameof(SessionClient.ListRequestsAsync),
        "session.permission.list",
        "get",
        "/api/session/{sessionID}/permission",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_9").ListRequestsAsync(options),
        RequestPath: "/api/session/ses_9/permission");

    private static readonly DeclaredErrorDoor ListRequestsSes100Door = new(
        nameof(SessionClient.ListRequestsAsync),
        "session.permission.list",
        "get",
        "/api/session/{sessionID}/permission",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").ListRequestsAsync(options),
        RequestPath: "/api/session/ses_100/permission");

    private static readonly DeclaredErrorDoor SetEnvironmentSes9Door = new(
        nameof(SessionClient.SetEnvironmentAsync),
        "session.environment",
        "put",
        "/api/session/{sessionID}/environment",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_9").SetEnvironmentAsync(
            new SessionEnvironmentRequest { Variables = new Dictionary<string, string>(StringComparer.Ordinal), }, options),
        RequestPath: "/api/session/ses_9/environment");

    private static readonly DeclaredErrorDoor SetEnvironmentSes100Door = new(
        nameof(SessionClient.SetEnvironmentAsync),
        "session.environment",
        "put",
        "/api/session/{sessionID}/environment",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").SetEnvironmentAsync(
            new SessionEnvironmentRequest { Variables = new Dictionary<string, string>(StringComparer.Ordinal), }, options),
        RequestPath: "/api/session/ses_100/environment");

    private static readonly DeclaredErrorDoor CreateFormDoor = new(
        nameof(SessionClient.CreateFormAsync),
        "session.form.create",
        "post",
        "/api/session/{sessionID}/form",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").CreateFormAsync(
            new SessionFormCreateRequest { Title = "Pick a name", Fields = [], }, options),
        RequestPath: "/api/session/ses_100/form");

    private static readonly DeclaredErrorDoor GetFormFrm9Door = new(
        nameof(SessionClient.GetFormAsync),
        "session.form.get",
        "get",
        "/api/session/{sessionID}/form/{formID}",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").GetFormAsync("frm_9", options),
        RequestPath: "/api/session/ses_100/form/frm_9");

    private static readonly DeclaredErrorDoor GetFormFrm1Door = new(
        nameof(SessionClient.GetFormAsync),
        "session.form.get",
        "get",
        "/api/session/{sessionID}/form/{formID}",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").GetFormAsync("frm_1", options),
        RequestPath: "/api/session/ses_100/form/frm_1");

    private static readonly SessionFormReplyRequest BlueAnswer = new()
    {
        Answer = new Dictionary<string, FormValue>(StringComparer.Ordinal) { ["q1"] = FormValue.FromText("blue"), },
    };

    private static readonly SessionFormReplyRequest EmptyAnswer = new()
    {
        Answer = new Dictionary<string, FormValue>(StringComparer.Ordinal),
    };

    private static readonly DeclaredErrorDoor ReplyToFormBlueAnswerDoor = new(
        nameof(SessionClient.ReplyToFormAsync),
        "session.form.reply",
        "post",
        "/api/session/{sessionID}/form/{formID}/reply",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").ReplyToFormAsync("frm_1", BlueAnswer, options),
        RequestPath: "/api/session/ses_100/form/frm_1/reply");

    private static readonly DeclaredErrorDoor ReplyToFormEmptyAnswerDoor = new(
        nameof(SessionClient.ReplyToFormAsync),
        "session.form.reply",
        "post",
        "/api/session/{sessionID}/form/{formID}/reply",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").ReplyToFormAsync("frm_1", EmptyAnswer, options),
        RequestPath: "/api/session/ses_100/form/frm_1/reply");

    private static readonly DeclaredErrorDoor MarkViewedSes9Door = new(
        nameof(SessionClient.MarkViewedAsync),
        "session.view",
        "post",
        "/api/session/{sessionID}/view",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_9").MarkViewedAsync(
            new SessionViewRequest { Idle = 1, }, options),
        RequestPath: "/api/session/ses_9/view");

    private static readonly DeclaredErrorDoor MarkViewedSes100Door = new(
        nameof(SessionClient.MarkViewedAsync),
        "session.view",
        "post",
        "/api/session/{sessionID}/view",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").MarkViewedAsync(
            new SessionViewRequest { Idle = 1, }, options),
        RequestPath: "/api/session/ses_100/view");

    private static readonly DeclaredErrorDoor UpdateSes100Door = new(
        nameof(SessionClient.UpdateAsync),
        "session.update",
        "patch",
        "/api/session/{sessionID}",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_100").UpdateAsync(
            new SessionUpdateRequest { Permissions = new Optional<IReadOnlyList<PermissionRule>?>([]), }, options),
        RequestPath: "/api/session/ses_100");

    private static readonly DeclaredErrorDoor UpdateSes9Door = new(
        nameof(SessionClient.UpdateAsync),
        "session.update",
        "patch",
        "/api/session/{sessionID}",
        static async (client, options) => await client.Sessions.GetSessionClient("ses_9").UpdateAsync(
            new SessionUpdateRequest { Permissions = new Optional<IReadOnlyList<PermissionRule>?>([]), }, options),
        RequestPath: "/api/session/ses_9");

    private static readonly DeclaredErrorDoor ListSessionsDoor = new(
        nameof(SessionsClient.ListSessionsAsync),
        "session.list",
        "get",
        "/api/session",
        static async (client, options) => await client.Sessions.ListSessionsAsync(requestOptions: options));

    private static readonly DeclaredErrorDoor CreateSessionDefaultDoor = new(
        nameof(SessionsClient.CreateSessionAsync),
        "session.create",
        "post",
        "/api/session",
        static async (client, options) => await client.Sessions.CreateSessionAsync(requestOptions: options));

    private static readonly DeclaredErrorDoor CreateSessionParentIdSes9Door = new(
        nameof(SessionsClient.CreateSessionAsync),
        "session.create",
        "post",
        "/api/session",
        static async (client, options) => await client.Sessions.CreateSessionAsync(new SessionCreateRequest { ParentId = "ses_9" }, options));

    private static readonly DeclaredErrorDoor GetActiveDoor = new(
        nameof(SessionsClient.GetActiveAsync),
        "session.active",
        "get",
        "/api/session/active",
        static async (client, options) => await client.Sessions.GetActiveAsync(options));

    private static readonly DeclaredErrorDoor GetSessionStatsDoor = new(
        nameof(ExperimentalClient.GetSessionStatsAsync),
        "experimental.session.stats",
        "get",
        "/api/experimental/session/stats",
        static async (client, options) => await client.Experimental.GetSessionStatsAsync(requestOptions: options));

    public static IEnumerable<Func<DeclaredErrorCase>> Rows() =>
    [
        static () => new(
            "session.get:404:SessionNotFoundError",
            GetDoor,
            HttpStatusCode.NotFound,
            WireBodyData.SessionNotFoundError,
            "SessionNotFoundError",
            typeof(SessionNotFoundError),
            "#/paths/~1api~1session~1{sessionID}/get/responses/404/content/application~1json/schema"),
        static () => new(
            "session.get:401:UnauthorizedError",
            GetDoor,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1session~1{sessionID}/get/responses/401/content/application~1json/schema"),
        static () => new(
            "session.permission.get:404:PermissionNotFoundError",
            GetPermissionDoor,
            HttpStatusCode.NotFound,
            WireBodyData.PermissionNotFoundError,
            "PermissionNotFoundError",
            typeof(PermissionNotFoundError),
            "#/paths/~1api~1session~1{sessionID}~1permission~1{requestID}/get/responses/404/content/application~1json/schema/anyOf/1"),
        static () => new(
            "session.message.list:404:SessionNotFoundError",
            ListMessagesDoor,
            HttpStatusCode.NotFound,
            WireBodyData.SessionNotFoundError,
            "SessionNotFoundError",
            typeof(SessionNotFoundError),
            "#/paths/~1api~1session~1{sessionID}~1message/get/responses/404/content/application~1json/schema"),
        static () => new(
            "session.diff:404:MessageNotFoundError",
            GetDiffFromMsg9Door,
            HttpStatusCode.NotFound,
            WireBodyData.MessageNotFoundError,
            "MessageNotFoundError",
            typeof(MessageNotFoundError),
            "#/paths/~1api~1session~1{sessionID}~1diff/get/responses/404/content/application~1json/schema/anyOf/0"),
        static () => new(
            "session.generate:400:InvalidRequestError",
            GenerateTextDoor,
            HttpStatusCode.BadRequest,
            WireBodyData.InvalidRequestError,
            "InvalidRequestError",
            typeof(InvalidRequestError),
            "#/paths/~1api~1session~1{sessionID}~1generate/post/responses/400/content/application~1json/schema"),
        static () => new(
            "session.generate:502:SkillLoadError",
            GenerateTextDoor,
            HttpStatusCode.BadGateway,
            WireBodyData.SkillLoadError,
            "SkillLoadError",
            typeof(SkillLoadError),
            "#/paths/~1api~1session~1{sessionID}~1generate/post/responses/502/content/application~1json/schema"),
        static () => new(
            "session.prompt:502:SkillLoadError",
            PromptDoor,
            HttpStatusCode.BadGateway,
            WireBodyData.SkillLoadError,
            "SkillLoadError",
            typeof(SkillLoadError),
            "#/paths/~1api~1session~1{sessionID}~1prompt/post/responses/502/content/application~1json/schema"),
    ];

    public static IEnumerable<Func<DeclaredErrorCase>> Rows2() =>
    [
        static () => new(
            "session.diff:400:InvalidRequestError",
            GetDiffDefaultDoor,
            HttpStatusCode.BadRequest,
            WireBodyData.InvalidRequestError,
            "InvalidRequestError",
            typeof(InvalidRequestError),
            "#/paths/~1api~1session~1{sessionID}~1diff/get/responses/400/content/application~1json/schema"),
        static () => new(
            "session.context:404:SessionNotFoundError",
            GetContextSes9Door,
            HttpStatusCode.NotFound,
            WireBodyData.SessionNotFoundError,
            "SessionNotFoundError",
            typeof(SessionNotFoundError),
            "#/paths/~1api~1session~1{sessionID}~1context/get/responses/404/content/application~1json/schema"),
        static () => new(
            "session.context:401:UnauthorizedError",
            GetContextSes100Door,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1session~1{sessionID}~1context/get/responses/401/content/application~1json/schema"),
        static () => new(
            "session.form.list:404:SessionNotFoundError",
            ListFormsSes9Door,
            HttpStatusCode.NotFound,
            WireBodyData.SessionNotFoundError,
            "SessionNotFoundError",
            typeof(SessionNotFoundError),
            "#/paths/~1api~1session~1{sessionID}~1form/get/responses/404/content/application~1json/schema/anyOf/0"),
        static () => new(
            "session.form.list:401:UnauthorizedError",
            ListFormsSes100Door,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1session~1{sessionID}~1form/get/responses/401/content/application~1json/schema"),
    ];

    public static IEnumerable<Func<DeclaredErrorCase>> Rows3() =>
    [
        static () => new(
            "session.inbox.list:404:SessionNotFoundError",
            ListInboxSes9Door,
            HttpStatusCode.NotFound,
            WireBodyData.SessionNotFoundError,
            "SessionNotFoundError",
            typeof(SessionNotFoundError),
            "#/paths/~1api~1session~1{sessionID}~1inbox/get/responses/404/content/application~1json/schema"),
        static () => new(
            "session.inbox.list:401:UnauthorizedError",
            ListInboxSes100Door,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1session~1{sessionID}~1inbox/get/responses/401/content/application~1json/schema"),
        static () => new(
            "experimental.session.instructions.entry.list:404:SessionNotFoundError",
            ListSessionInstructionsEntriesSes9Door,
            HttpStatusCode.NotFound,
            WireBodyData.SessionNotFoundError,
            "SessionNotFoundError",
            typeof(SessionNotFoundError),
            "#/paths/~1api~1experimental~1session~1{sessionID}~1instructions~1entries/get/responses/404/content/application~1json/schema"),
        static () => new(
            "experimental.session.instructions.entry.list:401:UnauthorizedError",
            ListSessionInstructionsEntriesSes100Door,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1experimental~1session~1{sessionID}~1instructions~1entries/get/responses/401/content/application~1json/schema"),
        static () => new(
            "session.permission.list:404:SessionNotFoundError",
            ListRequestsSes9Door,
            HttpStatusCode.NotFound,
            WireBodyData.SessionNotFoundError,
            "SessionNotFoundError",
            typeof(SessionNotFoundError),
            "#/paths/~1api~1session~1{sessionID}~1permission/get/responses/404/content/application~1json/schema/anyOf/0"),
        static () => new(
            "session.permission.list:401:UnauthorizedError",
            ListRequestsSes100Door,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1session~1{sessionID}~1permission/get/responses/401/content/application~1json/schema"),
    ];

    public static IEnumerable<Func<DeclaredErrorCase>> Rows4() =>
    [
        static () => new(
            "session.environment:404:SessionNotFoundError",
            SetEnvironmentSes9Door,
            HttpStatusCode.NotFound,
            WireBodyData.SessionNotFoundError,
            "SessionNotFoundError",
            typeof(SessionNotFoundError),
            "#/paths/~1api~1session~1{sessionID}~1environment/put/responses/404/content/application~1json/schema"),
        static () => new(
            "session.environment:401:UnauthorizedError",
            SetEnvironmentSes100Door,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1session~1{sessionID}~1environment/put/responses/401/content/application~1json/schema"),
        static () => new(
            "session.form.create:409:ConflictError",
            CreateFormDoor,
            HttpStatusCode.Conflict,
            WireBodyData.ConflictError,
            "ConflictError",
            typeof(ConflictError),
            "#/paths/~1api~1session~1{sessionID}~1form/post/responses/409/content/application~1json/schema"),
        static () => new(
            "session.form.create:401:UnauthorizedError",
            CreateFormDoor,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1session~1{sessionID}~1form/post/responses/401/content/application~1json/schema"),
        static () => new(
            "session.form.get:404:FormNotFoundError",
            GetFormFrm9Door,
            HttpStatusCode.NotFound,
            "{\"_tag\":\"FormNotFoundError\",\"id\":\"frm_9\",\"message\":\"gone\"}",
            "FormNotFoundError",
            typeof(FormNotFoundError),
            "#/paths/~1api~1session~1{sessionID}~1form~1{formID}/get/responses/404/content/application~1json/schema/anyOf/1"),
        static () => new(
            "session.form.get:401:UnauthorizedError",
            GetFormFrm1Door,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1session~1{sessionID}~1form~1{formID}/get/responses/401/content/application~1json/schema"),
    ];

    public static IEnumerable<Func<DeclaredErrorCase>> Rows5() =>
    [
        static () => new(
            "session.form.reply:400:FormInvalidAnswerError",
            ReplyToFormBlueAnswerDoor,
            HttpStatusCode.BadRequest,
            "{\"_tag\":\"FormInvalidAnswerError\",\"id\":\"frm_1\",\"message\":\"wrong shape\"}",
            "FormInvalidAnswerError",
            typeof(FormInvalidAnswerError),
            "#/paths/~1api~1session~1{sessionID}~1form~1{formID}~1reply/post/responses/400/content/application~1json/schema/anyOf/0"),
        static () => new(
            "session.form.reply:401:UnauthorizedError",
            ReplyToFormEmptyAnswerDoor,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1session~1{sessionID}~1form~1{formID}~1reply/post/responses/401/content/application~1json/schema"),
        static () => new(
            "session.view:404:SessionNotFoundError",
            MarkViewedSes9Door,
            HttpStatusCode.NotFound,
            WireBodyData.SessionNotFoundError,
            "SessionNotFoundError",
            typeof(SessionNotFoundError),
            "#/paths/~1api~1session~1{sessionID}~1view/post/responses/404/content/application~1json/schema"),
        static () => new(
            "session.view:401:UnauthorizedError",
            MarkViewedSes100Door,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1session~1{sessionID}~1view/post/responses/401/content/application~1json/schema"),
        static () => new(
            "session.update:400:InvalidRequestError",
            UpdateSes100Door,
            HttpStatusCode.BadRequest,
            WireBodyData.InvalidRequestError,
            "InvalidRequestError",
            typeof(InvalidRequestError),
            "#/paths/~1api~1session~1{sessionID}/patch/responses/400/content/application~1json/schema"),
        static () => new(
            "session.update:404:SessionNotFoundError",
            UpdateSes9Door,
            HttpStatusCode.NotFound,
            WireBodyData.SessionNotFoundError,
            "SessionNotFoundError",
            typeof(SessionNotFoundError),
            "#/paths/~1api~1session~1{sessionID}/patch/responses/404/content/application~1json/schema/anyOf/0"),
        static () => new(
            "session.update:401:UnauthorizedError",
            UpdateSes100Door,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1session~1{sessionID}/patch/responses/401/content/application~1json/schema"),
    ];

    public static IEnumerable<Func<DeclaredErrorCase>> Rows6() =>
    [
        static () => new(
            "session.list:400:InvalidCursorError",
            ListSessionsDoor,
            HttpStatusCode.BadRequest,
            WireBodyData.InvalidCursorError,
            "InvalidCursorError",
            typeof(InvalidCursorError),
            "#/paths/~1api~1session/get/responses/400/content/application~1json/schema/anyOf/0"),
        static () => new(
            "session.list:400:InvalidRequestError",
            ListSessionsDoor,
            HttpStatusCode.BadRequest,
            WireBodyData.InvalidRequestError,
            "InvalidRequestError",
            typeof(InvalidRequestError),
            "#/paths/~1api~1session/get/responses/400/content/application~1json/schema/anyOf/1"),
        static () => new(
            "session.create:400:InvalidRequestError",
            CreateSessionDefaultDoor,
            HttpStatusCode.BadRequest,
            WireBodyData.InvalidRequestError,
            "InvalidRequestError",
            typeof(InvalidRequestError),
            "#/paths/~1api~1session/post/responses/400/content/application~1json/schema"),
        static () => new(
            "session.create:404:SessionNotFoundError",
            CreateSessionParentIdSes9Door,
            HttpStatusCode.NotFound,
            WireBodyData.SessionNotFoundError,
            "SessionNotFoundError",
            typeof(SessionNotFoundError),
            "#/paths/~1api~1session/post/responses/404/content/application~1json/schema"),
        static () => new(
            "session.active:400:InvalidRequestError",
            GetActiveDoor,
            HttpStatusCode.BadRequest,
            WireBodyData.InvalidRequestError,
            "InvalidRequestError",
            typeof(InvalidRequestError),
            "#/paths/~1api~1session~1active/get/responses/400/content/application~1json/schema"),
        static () => new(
            "session.active:401:UnauthorizedError",
            GetActiveDoor,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1session~1active/get/responses/401/content/application~1json/schema"),
        static () => new(
            "experimental.session.stats:400:InvalidRequestError",
            GetSessionStatsDoor,
            HttpStatusCode.BadRequest,
            WireBodyData.InvalidRequestError,
            "InvalidRequestError",
            typeof(InvalidRequestError),
            "#/paths/~1api~1experimental~1session~1stats/get/responses/400/content/application~1json/schema"),
        static () => new(
            "experimental.session.stats:401:UnauthorizedError",
            GetSessionStatsDoor,
            HttpStatusCode.Unauthorized,
            WireBodyData.UnauthorizedError,
            "UnauthorizedError",
            typeof(UnauthorizedError),
            "#/paths/~1api~1experimental~1session~1stats/get/responses/401/content/application~1json/schema"),
    ];
}
