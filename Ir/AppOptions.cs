using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yuc.Ir;

/** 入口引用的原生模块及其导出的类型。 */
internal sealed record NativeType(string Module, string Type);

/** 只参与启动代码生成，不把应用服务传给预览器。 */
internal sealed class AppOptions {
    public string? Title { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public NativeType? Window { get; init; }
    public List<NativeType> Services { get; init; } = [];

    public IEnumerable<NativeType> NativeTypes() => Window is null ? Services : Services.Prepend(Window);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(AppOptions))]
internal partial class AppJson : JsonSerializerContext { }
