using AppBroker.Core;

using Microsoft.OpenApi;

using Swashbuckle.AspNetCore.SwaggerGen;

using System.Text.Json.Nodes;

namespace AppBroker.Runtime.Swagger;

internal class EnumSchemaFilter : ISchemaFilter
{
    private readonly Type[] intEnums = [typeof(Command)];
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (schema is not OpenApiSchema openSchema)
            return;
        if (intEnums.Contains(context.Type))
        {
            openSchema.Enum.Clear();
            openSchema.Type = JsonSchemaType.Integer;

            var enumUnderlyingType = Enum.GetUnderlyingType(context.Type);
            openSchema.Format = enumUnderlyingType.Name.ToLower();
        }
        else if (context.Type.IsEnum)
        {
            var array = new JsonNodeExtension(new JsonArray(Enum.GetNames(context.Type).Select(n => JsonValue.Create(n)).ToArray()));
            // NSwag
            openSchema.Extensions.Add("x-enumNames", array);
            // Openapi-generator
            openSchema.Extensions.Add("x-enum-varnames", array);
        }
    }
}
