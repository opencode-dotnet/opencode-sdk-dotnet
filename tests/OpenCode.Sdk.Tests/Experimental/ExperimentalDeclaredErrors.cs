using System.Net;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Common.Support;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Experimental;

public static class ExperimentalDeclaredErrors
{
    private static readonly DeclaredErrorDoor WriteFileDoor = new(
        nameof(ExperimentalClient.WriteFileAsync),
        "experimental.fs.write",
        "post",
        "/api/experimental/fs/write",
        static async (client, options) =>
        {
            using var content = new MemoryStream([0x01]);
            return await client.Experimental.WriteFileAsync(
                new ExperimentalFsWriteRequest { Path = "a.bin" }, content, options);
        });

    private static readonly DeclaredErrorDoor ActivateSessionSkillDoor = new(
        nameof(ExperimentalClient.ActivateSessionSkillAsync),
        "experimental.session.skill",
        "post",
        "/api/experimental/session/{sessionID}/skill",
        static async (client, options) => await client.Experimental.ActivateSessionSkillAsync(
            "ses_9", new ExperimentalSessionSkillRequest { Id = "skill_9", }, options),
        RequestPath: "/api/experimental/session/ses_9/skill");

    private static readonly DeclaredErrorDoor GetSkillFileDoor = new(
        nameof(ExperimentalClient.GetSkillFileAsync),
        "experimental.skill.file",
        "get",
        "/api/experimental/skill/{skillID}/file/*",
        static async (client, options) => await client.Experimental.GetSkillFileAsync(
            "skill_9", new ExperimentalSkillFileRequest { Path = "SKILL.md", }, options),
        RequestPath: "/api/experimental/skill/skill_9/file/SKILL.md");

    public static IEnumerable<Func<DeclaredErrorCase>> Rows() =>
    [
        static () => new(
            "experimental.fs.write:400:InvalidRequestError",
            WriteFileDoor,
            HttpStatusCode.BadRequest,
            WireBodyData.InvalidRequestError,
            "InvalidRequestError",
            typeof(InvalidRequestError),
            "#/paths/~1api~1experimental~1fs~1write/post/responses/400/content/application~1json/schema"),
        static () => new(
            "experimental.session.skill:502:SkillLoadError",
            ActivateSessionSkillDoor,
            HttpStatusCode.BadGateway,
            WireBodyData.SkillLoadError,
            "SkillLoadError",
            typeof(SkillLoadError),
            "#/paths/~1api~1experimental~1session~1{sessionID}~1skill/post/responses/502/content/application~1json/schema"),
        static () => new(
            "experimental.skill.file:502:SkillLoadError",
            GetSkillFileDoor,
            HttpStatusCode.BadGateway,
            WireBodyData.SkillLoadError,
            "SkillLoadError",
            typeof(SkillLoadError),
            "#/paths/~1api~1experimental~1skill~1{skillID}~1file~1*/get/responses/502/content/application~1json/schema"),
    ];
}
