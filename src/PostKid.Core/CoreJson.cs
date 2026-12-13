using System.Text.Json.Serialization;
using PostKid.Core.Models;

namespace PostKid.Core;

/// <summary>Source-generated JSON contracts (trim/AOT friendly) for everything stored as JSON in the workspace.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(RequestDefinition))]
[JsonSerializable(typeof(AuthConfig))]
[JsonSerializable(typeof(List<KeyValueEntry>))]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(CollectionSource))]
[JsonSerializable(typeof(ItemSource))]
public sealed partial class CoreJson : JsonSerializerContext;
