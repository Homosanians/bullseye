using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// The OpenAPI document of the API for programs. An administrator downloads it from the server, and the documentation site has a copy.
/// </summary>
internal static class IntegrationDocument
{
    /// <summary>What the document calls the token in the <c>Authorization</c> header.</summary>
    private const string TokenScheme = "accessToken";

    /// <summary>What a program may send, by the field's name on the wire. What it is answered can gain values, and is not listed.</summary>
    private static readonly Dictionary<string, string[]> Choices = new(StringComparer.Ordinal)
    {
        ["mode"] = [.. BuiltInModes.All],
        ["hold"] = [ModesApi.HoldSchedule, ModesApi.HoldIndefinite],
    };

    public static void Describe(OpenApiOptions openApi)
    {
        // Without this a document also takes every route that names none, and those are the app's.
        openApi.ShouldInclude = route => string.Equals(route.GroupName, IntegrationApi.DocumentName, StringComparison.Ordinal);
        openApi.AddDocumentTransformer(async (document, context, cancellation) =>
        {
            document.Info.Title = "Bullseye API for programs";
            document.Info.Description = "What a program may ask Bullseye with an access token. This version only grows: pass over fields, kinds and messages you do not know.";
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
            {
                [TokenScheme] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", Description = "An access token, made by an administrator." },
            };
            document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(TokenScheme, document)] = [] }];

            // No route answers it: it comes over the socket. Its event is the one the routes answer.
            OpenApiSchema message = await context.GetOrCreateSchemaAsync(typeof(IntegrationMessage), null, cancellation).ConfigureAwait(false);
            message.Description = "A message of the stream. Its type is hello, event, live or heartbeat; pass over any other. Only an event has the event, and replayed when it changed before the stream was opened.";
            message.Properties!["event"] = new OpenApiSchemaReference(nameof(IntegrationEvent), document);
            document.AddComponent(nameof(IntegrationMessage), message);
        });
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
                DescribeProblem(schema);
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
            // From what the route asks of the token, so it cannot say another right than the one that is asked for.
            AccessAction? action = context.Description.ActionDescriptor.EndpointMetadata.OfType<TokenGate.TokenRouteMetadata>().Single().Action;
            string needs = action is { } needed ? $"Needs the right `{TokenRightRules.WireName(TokenRightRules.NeededFor(needed))}`." : "Any token may ask.";
            operation.Description = string.IsNullOrEmpty(operation.Description) ? needs : $"{operation.Description} {needs}";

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

    /// <summary>Why a module may be refused at these addresses.</summary>
    private static readonly string[] ModuleReasons =
        [ModuleRefusals.NotAllowedYet, ModuleRefusals.Off, ModuleRefusals.DeveloperModeOff, ModuleRefusals.RightMissing, ModuleRefusals.OverLimit];

    /// <summary>What a problem of this API can hold beside the fields every problem has.</summary>
    private static void DescribeProblem(OpenApiSchema schema)
    {
        schema.Properties ??= new Dictionary<string, IOpenApiSchema>();
        schema.Properties["right"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "With 403: the right the token or the added module lacks." };
        schema.Properties["reason"] = new OpenApiSchema
        {
            Type = JsonSchemaType.String,
            Description = "With 403 and 429, for an added module alone: why it may not do this.",
            Enum = [.. ModuleReasons.Select(reason => (JsonNode)reason)],
        };
        schema.Properties["cursor"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "With 410: a cursor to go on from, once the list was read again." };
        schema.Properties["errors"] = new OpenApiSchema
        {
            Type = JsonSchemaType.Array,
            Description = "With 422: what is wrong, field by field.",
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
    }

    /// <summary>The document, in the version of OpenAPI the app's own is served in.</summary>
    public static async Task<IResult> AnswerAsync(
        [FromKeyedServices(IntegrationApi.DocumentName)] IOpenApiDocumentProvider documents, IOptionsMonitor<OpenApiOptions> options, CancellationToken aborted)
    {
        OpenApiDocument document = await documents.GetOpenApiDocumentAsync(aborted).ConfigureAwait(false);
        string json = await document.SerializeAsJsonAsync(options.Get(IntegrationApi.DocumentName).OpenApiVersion, aborted).ConfigureAwait(false);
        return Results.Text(json, "application/json");
    }
}
