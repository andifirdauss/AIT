using AIThread.Common.Localization;
using AIThread.Service.Orchestration;
using AIThread.Service.Workspace;

namespace AIThread.Tests;

public class DeterministicExecutionTests
{
    private static readonly PlanTransform Property = new()
    {
        Kind = "addProperty", Target = "OrderDto", Expected = "public class OrderDto", Type = "int", Name = "Count"
    };

    private static string? Prepare(string content, PlanTransform transform, string file = "Orders.cs", string action = PlanTask.Edit) =>
        DeterministicExecution.TryPrepare(new PlanTask { File = file, Action = action, Transform = transform }, new TextFileState(true, content, false, "\n"));

    private static string Apply(string content, PlanTransform transform)
    {
        using var language = Lang.Use("en");
        var reply = Assert.IsType<string>(Prepare(content, transform));
        var parsed = EditBlockParser.Parse(reply);
        Assert.Empty(parsed.Errors);
        Assert.False(string.IsNullOrWhiteSpace(parsed.Summary));
        var result = EditApplier.Apply(new TextFileState(true, content, false, "\n"), parsed.Blocks);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        return result.Content;
    }

    [Fact]
    public void Persisted_plan_keeps_the_transform_and_distinct_composite_members()
    {
        const string plan = """
            {"summary":"Orders","tasks":[
              {"id":"T1","file":"Orders.cs","instruction":"Add Count.","transform":{"kind":"addProperty","target":"OrderDto","expected":"public class OrderDto","name":"Count","type":"int"}},
              {"id":"T2","file":"A.cs","batch":"pair"}, {"id":"T3","file":"B.cs","action":"create","batch":"pair"}
            ]}
            """;
        Assert.True(ThreadPlan.TryParse(plan, out var original, out var error), error);
        Assert.True(ThreadPlan.TryParse(original!.ToJson(), out var resumed, out error), error);
        Assert.Equal("pair", resumed!.Tasks[1].Batch);
        Assert.Equal(resumed.Tasks[1].Batch, resumed.Tasks[2].Batch);
        Assert.Equal("public class OrderDto\n{\n    public int Count { get; set; }\n}\n",
            Apply("public class OrderDto\n{\n}\n", resumed.Tasks[0].Transform!));
    }

    [Fact]
    public void Property_preserves_sibling_comments_tabs_and_absent_final_newline()
    {
        const string source = "namespace Api\n{\n\tpublic class OrderDto\n\t{\n\t\tpublic int Id { get; set; } // stable\n\t}\n\tpublic class Other {}\n}";
        const string changed = "namespace Api\n{\n\tpublic class OrderDto\n\t{\n\t\tpublic int Id { get; set; } // stable\n\t\tpublic string Label { get; set; } = string.Empty;\n\t}\n\tpublic class Other {}\n}";
        Assert.Equal(changed, Apply(source, Property with { Name = "Label", Type = "string" }));
    }

    [Theory]
    [InlineData("public class OrderDto\n{ public int count { get; set; } }")]
    [InlineData("namespace A {\npublic class OrderDto\n{} } namespace B { public class OrderDto {} }")]
    [InlineData("public class OrderDto\n{ int Count() => 1; }")]
    [InlineData("public sealed class OrderDto\n{}")]
    [InlineData("public class OrderDto\n{")]
    [InlineData("#if DEBUG\npublic class OrderDto\n{}\n#endif")]
    [InlineData("public class OrderDto\n{\n/*\n=======\n*/\n}")]
    [InlineData("public class OrderDto\n{\n// {{AIT_SECRET:token:id}}\n}")]
    public void Stale_ambiguous_invalid_or_untransportable_properties_use_the_executor(string source) => Assert.Null(Prepare(source, Property));

    [Fact]
    public void The_fast_path_does_not_accept_code_as_data_or_drop_unknown_options()
    {
        const string source = "public class OrderDto\n{}";
        Assert.Null(Prepare(source, Property with { Name = "Count {get;set;} public int Injected" }));
        Assert.Null(Prepare(source, Property with { Type = "int A; public int" }));
        Assert.Null(Prepare(source, Property with { Name = "class" }));
        Assert.Null(Prepare(source, Property with { Kind = "rewrite" }));
        Assert.Null(Prepare(source, Property, file: "Orders.ts"));
        Assert.Null(Prepare(source, Property, action: PlanTask.Create));
        Assert.Null(Prepare("public partial class OrderDto\n{}", Property with { Expected = "public partial class OrderDto" }));
        const string json = """
            {"tasks":[{"transform":{"kind":"addProperty","target":"OrderDto","expected":"public class OrderDto","name":"Count","type":"int","initializer":"23"}}]}
            """;
        Assert.True(ThreadPlan.TryParse(json, out var parsed, out var error), error);
        Assert.Null(Prepare(source, parsed!.Tasks[0].Transform!));
    }

    [Fact]
    public void Using_fixes_unresolved_type_without_stealing_documentation_or_license()
    {
        const string source = "// License\n/// Orders\nclass Items\n{\n    public List<int>? Ids { get; set; }\n}\n";
        var import = new PlanTransform { Kind = "addUsing", Expected = "class Items", Name = "System.Collections.Generic" };
        var changed = Apply(source, import);
        Assert.Equal("// License\nusing System.Collections.Generic;\n/// Orders\nclass Items\n{\n    public List<int>? Ids { get; set; }\n}\n", changed);
        Assert.Null(Prepare(changed, import with { Expected = "using System.Collections.Generic;" }));
        Assert.Null(Prepare(source, import with { Name = "System.Collections.Generic; using Unsafe" }));
        Assert.Null(Prepare(source, import with { Name = "Missing.Namespace" }));
    }

    [Fact]
    public void Rename_uses_symbol_binding_not_name_replacement()
    {
        const string source = "class Order\n{\n    int count = 9;\n    int Total()\n    {\n        int count = 1;\n        var label = \"count\"; // count\n        return count + this.count + label.Length;\n    }\n}\n";
        var rename = new PlanTransform { Kind = "renameLocal", Target = "count", Name = "quantity", Expected = "int count = 1;" };
        Assert.Equal("class Order\n{\n    int count = 9;\n    int Total()\n    {\n        int quantity = 1;\n        var label = \"count\"; // count\n        return quantity + this.count + label.Length;\n    }\n}\n", Apply(source, rename));
        Assert.Null(Prepare(source, rename with { Name = "label" }));
        Assert.Null(Prepare(source, rename with { Expected = "int count = 9;" }));
    }

    [Theory]
    [InlineData("return nameof(n);")]
    [InlineData("return new { n };")]
    [InlineData("return (n, 0);")]
    [InlineData("return n.ToString();")]
    public void Rename_declines_observable_projection_or_unproven_call(string body)
    {
        var rename = new PlanTransform { Kind = "renameLocal", Target = "n", Name = "quantity", Expected = "int n = 1;" };
        Assert.Null(Prepare($"class C {{ object Get() {{\nint n = 1;\n{body}\n}} }}", rename));
    }

    [Fact]
    public void Only_a_single_isolated_namespace_can_move()
    {
        var change = new PlanTransform { Kind = "changeNamespace", Target = "Old.Dtos", Name = "New.Dtos", Expected = "namespace Old.Dtos;" };
        Assert.Equal("// Old.Dtos\nnamespace New.Dtos;\nfile class Data {}", Apply("// Old.Dtos\nnamespace Old.Dtos;\nfile class Data {}", change));
        Assert.Null(Prepare("namespace Old.Dtos;\npublic class Data {}", change));
        Assert.Null(Prepare("namespace Old.Dtos;\nfile partial class Data {}", change));
        Assert.Null(Prepare("namespace Old.Dtos;\nfile class Data {}", change with { Target = "Earlier.Dtos" }));
    }
}
