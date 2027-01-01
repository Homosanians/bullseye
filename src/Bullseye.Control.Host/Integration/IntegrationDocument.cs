using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Modules.Added;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// The OpenAPI documents of the API for programs: of <c>v1</c>, which an administrator downloads from the server, and of the addresses for modules,
/// which may still change. The documentation site has a copy of each.
/// </summary>
internal static class IntegrationDocument
{
    /// <summary>What the document calls the token in the <c>Authorization</c> header.</summary>
    private const string TokenScheme = "accessToken";

    /// <summary>And a module's key.</summary>
    private const string KeyScheme = "moduleKey";

    /// <summary>What a program may send, by the field's name on the wire. What it is answered can gain values, and is not listed.</summary>
    private static readonly Dictionary<string, string[]> Choices = new(StringComparer.Ordinal)
    {
        ["mode"] = [.. BuiltInModes.All],
        ["hold"] = [ModesApi.HoldSchedule, ModesApi.HoldIndefinite],
    };

    public static void Describe(OpenApiOptions openApi)
    {
        DescribeRoutes(openApi, IntegrationApi.DocumentName, problem =>
        {
            problem["right"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "With 403: the right the token or the added module lacks." };
            problem["reason"] = ReasonOf("With 403 and 429, for an added module alone: why it may not do this.", ModuleReasons);
            problem["cursor"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "With 410: a cursor to go on from, once the list was read again." };
            problem["errors"] = ErrorsOf("With 422: what is wrong, field by field.");
        });
        openApi.AddDocumentTransformer(async (document, context, cancellation) =>
        {
            document.Info.Title = "Bullseye API for programs";
            document.Info.Description = "What a program may ask Bullseye with an access token. This version only grows: pass over fields, kinds and messages you do not know.";
            OpenWith(document, TokenScheme, "An access token, made by an administrator.");

            // No route answers it: it comes over the socket. Its event is the one the routes answer.
            OpenApiSchema message = await context.GetOrCreateSchemaAsync(typeof(IntegrationMessage), null, cancellation).ConfigureAwait(false);
            message.Description = "A message of the stream. Its type is hello, event, live or heartbeat; pass over any other. Only an event has the event, and replayed when it changed before the stream was opened.";
            message.Properties!["event"] = new OpenApiSchemaReference(nameof(IntegrationEvent), document);
            document.AddComponent(nameof(IntegrationMessage), message);
        });
    }

    /// <summary>The document of the addresses for modules alone.</summary>
    public static void DescribePreview(OpenApiOptions openApi)
    {
        DescribeRoutes(openApi, ModuleAddresses.DocumentName, problem =>
        {
            problem["reason"] = ReasonOf("With 429: why it may not do this.", ModuleRefusals.OverLimit);
            problem["errors"] = ErrorsOf("With 400 and 409: what is wrong with the manifest, field by field.");
        });
        openApi.AddOperationTransformer((operation, _, _) =>
        {
            operation.Responses![StatusCodes.Status401Unauthorized.ToString(CultureInfo.InvariantCulture)].Description = "The key is refused. " + ModuleAddresses.KeyRefused;
            return Task.CompletedTask;
        });
        openApi.AddDocumentTransformer(async (document, context, cancellation) =>
        {
            document.Info.Title = "Bullseye API for modules";
            document.Info.Version = "preview";
            document.Info.Description = "What a module that is not part of Bullseye sends and asks with its key. These addresses may still change. With the rights it was given, a module also reads the API for programs.";
            OpenWith(document, KeyScheme, "The module's key, made by an administrator.");

            // No route answers it: it comes over the channel. Its state is the one the routes answer.
            OpenApiSchema message = await context.GetOrCreateSchemaAsync(typeof(ModuleChannelMessage), null, cancellation).ConfigureAwait(false);
            message.Description = "A message of the channel. Its type is state or alive; pass over any other. Only a state has the state.";
            message.Properties!["state"] = new OpenApiSchemaReference(nameof(ModuleState), document);
            document.AddComponent(nameof(ModuleChannelMessage), message);
        });
    }

    private static void OpenWith(OpenApiDocument document, string scheme, string description)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
        {
            [scheme] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", Description = description },
        };
        document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(scheme, document)] = [] }];
    }

    /// <param name="describeProblem">Adds what a problem at these routes can hold beside the fields every problem has.</param>
    private static void DescribeRoutes(OpenApiOptions openApi, string name, Action<IDictionary<string, IOpenApiSchema>> describeProblem)
    {
        // Without this a document also takes every route that names none, and those are the app's.
        openApi.ShouldInclude = route => string.Equals(route.GroupName, name, StringComparison.Ordinal);
        openApi.AddSchemaTransformer((schema, context, _) =>
        {
            // The generator requires every field of a record, also one that is left out of the answer when it has nothing to say.
            foreach (JsonPropertyInfo field in context.JsonTypeInfo.Properties)
            {
                if (field.AttributeProvider?.GetCustomAttributes(typeof(JsonIgnoreAttribute), true) is [JsonIgnoreAttribute { Condition: JsonIgnoreCondition.WhenWritingNull }])
                {
                    schema.Required?.Remove(field.Name);
                }
            }

            // The host reads a number written as text too, and the generator takes that for what it answers.
            if (schema.Type is { } type && type.HasFlag(JsonSchemaType.String) && (type & (JsonSchemaType.Number | JsonSchemaType.Integer)) != 0)
            {
                schema.Type = type & ~JsonSchemaType.String;
                schema.Pattern = null;
            }

            if (context.JsonTypeInfo.Type == typeof(ProblemDetails) && context.JsonPropertyInfo is null)
            {
                describeProblem(schema.Properties ??= new Dictionary<string, IOpenApiSchema>());
            }
            else if (context.JsonTypeInfo.Type == typeof(IntegrationModeSwitch))
            {
                foreach ((string field, string[] values) in Choices)
                {
                    schema.Properties![field] = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [.. values.Select(value => (JsonNode)value)] };
                }
            }

            return Task.CompletedTask;
        });
        openApi.AddOperationTransformer((operation, context, _) =>
        {
            operation.Description = string.Join(' ', WordsOf(operation.Description, context.Description.ActionDescriptor.EndpointMetadata));

            foreach (AnswerHeader header in context.Description.ActionDescriptor.EndpointMetadata.OfType<AnswerHeader>())
            {
                var answer = (OpenApiResponse)operation.Responses![header.Status.ToString(CultureInfo.InvariantCulture)];
                answer.Headers ??= new Dictionary<string, IOpenApiHeader>();
                answer.Headers[header.Name] = new OpenApiHeader { Description = header.Description, Schema = new OpenApiSchema { Type = header.Type, Format = header.Format } };
            }

            // The routes read these as text, so that a wrong one is refused in the words of a problem.
            foreach (OpenApiSchema schema in Asked("from", "to", "at"))
            {
                schema.Format = "date-time";
            }

            foreach (OpenApiSchema schema in Asked("limit"))
            {
                (schema.Type, schema.Minimum, schema.Maximum) = (JsonSchemaType.Integer, "1", IntegrationApi.MaxLimit.ToString(CultureInfo.InvariantCulture));
                schema.Default = IntegrationApi.MaxLimit;
            }

            return Task.CompletedTask;

            IEnumerable<OpenApiSchema> Asked(params string[] names) => (operation.Parameters ?? [])
                .Where(parameter => parameter.In == ParameterLocation.Query && names.Contains(parameter.Name, StringComparer.Ordinal))
                .Select(parameter => parameter.Schema).OfType<OpenApiSchema>();
        });
    }

    /// <summary>What is said of a route: its own words, and what it asks of the program, from the route itself so that it cannot say another right.</summary>
    private static IEnumerable<string> WordsOf(string? own, IList<object> metadata)
    {
        string[] words = string.IsNullOrEmpty(own) ? [] : [own];
        if (metadata.OfType<TokenGate.ModuleRouteMetadata>().SingleOrDefault() is { } forModules)
        {
            string open = forModules.Action is { } asked ? $"Needs the right `{ModuleRightRules.NamesOf(ModuleRightRules.NeededFor(asked))[0]}`." : "Needs no right.";
            return ["Preview: this address may still change.", .. words, forModules.Always ? $"{open} Answered also before the module is allowed, while it is off and with developer mode off." : open];
        }

        AccessAction? action = metadata.OfType<TokenGate.TokenRouteMetadata>().Single().Action;
        return [.. words, action is { } needed ? $"Needs the right `{TokenRightRules.WireName(TokenRightRules.NeededFor(needed))}`." : "Any token may ask."];
    }

    /// <summary>Why a module may be refused at the addresses for every program.</summary>
    private static readonly string[] ModuleReasons =
        [ModuleRefusals.NotAllowedYet, ModuleRefusals.Off, ModuleRefusals.DeveloperModeOff, ModuleRefusals.RightMissing, ModuleRefusals.OverLimit];

    private static OpenApiSchema ReasonOf(string description, params string[] reasons) => new()
    {
        Type = JsonSchemaType.String,
        Description = description,
        Enum = [.. reasons.Select(reason => (JsonNode)reason)],
    };

    /// <summary>The field errors of a problem, which differ by the status that has them.</summary>
    private static OpenApiSchema ErrorsOf(string description) => new()
    {
        Type = JsonSchemaType.Array,
        Description = description,
        Items = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["path"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["message"] = new OpenApiSchema { Type = JsonSchemaType.String },
            },
        },
    };

    /// <summary>The document, in the version of OpenAPI the app's own is served in.</summary>
    public static async Task<IResult> AnswerAsync(
        [FromKeyedServices(IntegrationApi.DocumentName)] IOpenApiDocumentProvider documents, IOptionsMonitor<OpenApiOptions> options, CancellationToken aborted)
    {
        OpenApiDocument document = await documents.GetOpenApiDocumentAsync(aborted).ConfigureAwait(false);
        string json = await document.SerializeAsJsonAsync(options.Get(IntegrationApi.DocumentName).OpenApiVersion, aborted).ConfigureAwait(false);
        return Results.Text(json, "application/json");
    }
}
