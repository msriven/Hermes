using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Hermes.Generators
{
    /// <summary>
    /// Generates command properties for methods marked with [Hermes.Command].
    /// Supports partial classes and records (also nested), CanExecute, observed properties,
    /// concurrency, debounce (with maxWait) and throttle (with trailing) for sync and async methods.
    /// </summary>
    [Generator]
    public sealed class CommandGenerator : IIncrementalGenerator
    {
        private const string AttributeMetadataName = "Hermes.CommandAttribute";

        private static readonly DiagnosticDescriptor TypeNotSupported = new DiagnosticDescriptor(
            "HRM001", "Unsupported containing type",
            "Method '{0}' has [Command], but its containing type (and every type it is nested in) must be a partial class or record",
            "Hermes", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor SignatureNotSupported = new DiagnosticDescriptor(
            "HRM002", "Unsupported command signature",
            "Method '{0}' has an unsupported signature for [Command]. Use void, Task or ValueTask with at most one value argument and an optional cancellation token for async commands.",
            "Hermes", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor ValueTypeParameter = new DiagnosticDescriptor(
            "HRM003", "Value-type parameter",
            "Sync command '{0}' has a non-nullable value-type parameter. Use a nullable parameter (T?) or an async command.",
            "Hermes", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor CanExecuteNotFound = new DiagnosticDescriptor(
            "HRM004", "CanExecute member not found",
            "CanExecute '{1}' for command '{0}' was not found as a bool property or bool method with a compatible signature and will be ignored",
            "Hermes", DiagnosticSeverity.Warning, true);

        private static readonly DiagnosticDescriptor DebounceAndThrottle = new DiagnosticDescriptor(
            "HRM005", "Conflicting timing options",
            "Command '{0}': DebounceMs and ThrottleMs cannot be used together",
            "Hermes", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor InvalidTiming = new DiagnosticDescriptor(
            "HRM006", "Invalid timing options",
            "Command '{0}': {1}",
            "Hermes", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor NameConflict = new DiagnosticDescriptor(
            "HRM007", "Command name conflict",
            "Type '{1}' already contains a member named '{0}'; set [Command(Name = ...)] to choose another name",
            "Hermes", DiagnosticSeverity.Error, true);

        private static readonly DiagnosticDescriptor InvalidObservedProperty = new DiagnosticDescriptor(
            "HRM008", "Invalid observed property",
            "Observed property path '{1}' for '{0}' must contain readable instance properties on objects implementing INotifyPropertyChanged",
            "Hermes", DiagnosticSeverity.Warning, true);

        private static readonly DiagnosticDescriptor InvalidGeneratedName = new DiagnosticDescriptor(
            "HRM009", "Invalid generated command options",
            "Command '{0}': {1}",
            "Hermes", DiagnosticSeverity.Error, true);

        private static readonly SymbolDisplayFormat QualifiedType = SymbolDisplayFormat.FullyQualifiedFormat
            .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
                | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var methods = context.SyntaxProvider.ForAttributeWithMetadataName(
                AttributeMetadataName,
                static (node, _) => node is MethodDeclarationSyntax,
                static (ctx, ct) => Analyze(ctx, ct));

            var sources = methods.Where(static model => model.Error == null)
                .Select(static (model, _) => Emit(model))
                .WithTrackingName("CommandSources");
            context.RegisterSourceOutput(sources, static (spc, source) =>
                spc.AddSource(source.Hint, SourceText.From(source.Text, Encoding.UTF8)));

            context.RegisterSourceOutput(methods, static (spc, model) =>
            {
                if (model.Error != null) spc.ReportDiagnostic(model.Error);
                foreach (var warning in model.Warnings)
                    spc.ReportDiagnostic(warning);
            });
        }

        private sealed class Model
        {
            public Diagnostic Error;
            public List<Diagnostic> Warnings = new List<Diagnostic>();
            public string Namespace;
            public string TypeKey;
            public List<string> Headers = new List<string>();
            public string MethodName;
            public string CommandName;
            public bool IsAsync;
            public bool IsValueTask;
            public bool HasCancellationToken;
            public bool IncludeCancelCommand;
            public string ParameterType;
            public string CanExecute;
            public List<string> Observed = new List<string>();
            public int Concurrency;
            public int DebounceMs;
            public int MaxWaitMs;
            public int ThrottleMs;
            public bool ThrottleTrailing;
        }

        private static Model Analyze(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
        {
            var method = (IMethodSymbol)ctx.TargetSymbol;
            var attribute = ctx.Attributes[0];
            var location = attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? method.Locations.FirstOrDefault();
            var compilation = (CSharpCompilation)ctx.SemanticModel.Compilation;
            var type = method.ContainingType;
            var model = new Model { MethodName = method.Name };

            string canExecuteName = null;
            string customName = null;
            foreach (var argument in attribute.NamedArguments)
            {
                switch (argument.Key)
                {
                    case "CanExecute":
                        canExecuteName = argument.Value.Value as string;
                        break;
                    case "Name":
                        customName = argument.Value.Value as string;
                        break;
                    case "ObservedProperties":
                        if (!argument.Value.IsNull)
                            foreach (var item in argument.Value.Values)
                                if (item.Value is string text) model.Observed.Add(text);
                        break;
                    case "IncludeCancelCommand":
                        model.IncludeCancelCommand = argument.Value.Value is true;
                        break;
                    case "Concurrency":
                        if (argument.Value.Value is int mode) model.Concurrency = mode;
                        break;
                    case "DebounceMs":
                        if (argument.Value.Value is int debounce) model.DebounceMs = debounce;
                        break;
                    case "MaxWaitMs":
                        if (argument.Value.Value is int maxWait) model.MaxWaitMs = maxWait;
                        break;
                    case "ThrottleMs":
                        if (argument.Value.Value is int throttle) model.ThrottleMs = throttle;
                        break;
                    case "ThrottleTrailing":
                        if (argument.Value.Value is bool trailing) model.ThrottleTrailing = trailing;
                        break;
                }
            }

            // Containing types (outermost first): every one must be a partial class/record
            var chain = new List<INamedTypeSymbol>();
            for (var t = type; t != null; t = t.ContainingType)
                chain.Insert(0, t);

            foreach (var t in chain)
            {
                bool partial = t.TypeKind == TypeKind.Class && !t.IsFileLocal && !type.IsStatic
                    && t.DeclaringSyntaxReferences
                        .Select(r => r.GetSyntax(ct))
                        .OfType<TypeDeclarationSyntax>()
                        .All(d => d.Modifiers.Any(SyntaxKind.PartialKeyword));
                if (!partial)
                {
                    model.Error = Diagnostic.Create(TypeNotSupported, location, method.Name);
                    return model;
                }

                model.Headers.Add((t.IsRecord ? "partial record " : "partial class ") + DeclarationName(t));
            }

            var ns = chain[0].ContainingNamespace;
            model.Namespace = ns == null || ns.IsGlobalNamespace ? null : ns.ToDisplayString();
            model.TypeKey = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

            // Signature
            bool isVoid = method.ReturnsVoid;
            model.IsValueTask = IsType(method.ReturnType, compilation, "System.Threading.Tasks.ValueTask");
            bool isAsync = model.IsValueTask || IsType(method.ReturnType, compilation, "System.Threading.Tasks.Task");
            var parameters = method.Parameters;
            bool lastIsToken = parameters.Length > 0
                && IsType(parameters[parameters.Length - 1].Type, compilation, "System.Threading.CancellationToken");
            int valueParameters = parameters.Length - (lastIsToken ? 1 : 0);

            if ((!isVoid && !isAsync)
                || valueParameters > 1
                || (lastIsToken && !isAsync)
                || parameters.Any(p => p.RefKind != RefKind.None)
                || method.IsGenericMethod || (isVoid && method.IsAsync)
                || (valueParameters == 1 && (parameters[0].Type.IsRefLikeType
                    || parameters[0].Type.TypeKind == TypeKind.Pointer || parameters[0].Type.TypeKind == TypeKind.FunctionPointer)))
            {
                model.Error = Diagnostic.Create(SignatureNotSupported, location, method.Name);
                return model;
            }

            model.IsAsync = isAsync;
            model.HasCancellationToken = lastIsToken;

            if (valueParameters == 1)
            {
                var parameterType = parameters[0].Type;
                bool isNullableValue = parameterType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
                if (!isAsync && parameterType.IsValueType && !isNullableValue)
                {
                    model.Error = Diagnostic.Create(ValueTypeParameter, location, method.Name);
                    return model;
                }
                model.ParameterType = parameterType.ToDisplayString(QualifiedType);
            }

            model.CommandName = GetCommandName(method.Name, customName);
            if (!IsIdentifier(model.CommandName) || (model.IncludeCancelCommand && !model.IsAsync))
            {
                var reason = !IsIdentifier(model.CommandName)
                    ? "Name must be a C# identifier"
                    : "IncludeCancelCommand requires an async method";
                model.Error = Diagnostic.Create(InvalidGeneratedName, location, method.Name, reason);
                return model;
            }

            // Timing options
            if (model.DebounceMs < 0 || model.MaxWaitMs < 0 || model.ThrottleMs < 0)
            {
                model.Error = Diagnostic.Create(InvalidTiming, location, method.Name, "DebounceMs, MaxWaitMs and ThrottleMs must not be negative");
                return model;
            }
            if (model.DebounceMs > 0 && model.ThrottleMs > 0)
            {
                model.Error = Diagnostic.Create(DebounceAndThrottle, location, method.Name);
                return model;
            }
            if (model.MaxWaitMs > 0 && model.DebounceMs == 0)
            {
                model.Error = Diagnostic.Create(InvalidTiming, location, method.Name, "MaxWaitMs requires DebounceMs");
                return model;
            }
            if (model.ThrottleTrailing && model.ThrottleMs == 0)
            {
                model.Error = Diagnostic.Create(InvalidTiming, location, method.Name, "ThrottleTrailing requires ThrottleMs");
                return model;
            }

            var generatedNames = GetGeneratedNames(model.CommandName, model.IncludeCancelCommand);
            var conflict = generatedNames.FirstOrDefault(name => name == type.Name || type.GetMembers(name).Length != 0)
                ?? FindGeneratedNameConflict(type, method, attribute.AttributeClass, generatedNames);
            if (conflict != null)
            {
                model.Error = Diagnostic.Create(NameConflict, location, conflict, type.Name);
                return model;
            }

            if (!string.IsNullOrEmpty(canExecuteName))
            {
                var parameterType = valueParameters == 1 ? parameters[0].Type : null;
                model.CanExecute = BuildCanExecute(compilation, type, canExecuteName, parameterType);
                if (model.CanExecute == null)
                    model.Warnings.Add(Diagnostic.Create(CanExecuteNotFound, location, method.Name, canExecuteName));
            }

            var validPaths = new List<string>();
            foreach (var path in model.Observed.Distinct())
            {
                var access = BuildObservedPath(compilation, type, path);
                if (access != null)
                    validPaths.Add(access);
                else
                    model.Warnings.Add(Diagnostic.Create(InvalidObservedProperty, location, method.Name, path));
            }
            model.Observed = validPaths;

            return model;
        }

        private static bool IsType(ITypeSymbol symbol, Compilation compilation, string metadataName)
            => SymbolEqualityComparer.Default.Equals(symbol, compilation.GetTypeByMetadataName(metadataName));

        private static bool IsIdentifier(string name)
            => SyntaxFacts.IsValidIdentifier(name) || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None;

        private static string EscapeIdentifier(string name)
            => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None || name.StartsWith("@", StringComparison.Ordinal)
                ? name : "@" + name;

        private static string DeclarationName(INamedTypeSymbol type)
        {
            var name = EscapeIdentifier(type.Name);
            return type.TypeParameters.Length == 0
                ? name
                : name + "<" + string.Join(", ", type.TypeParameters.Select(p => EscapeIdentifier(p.Name))) + ">";
        }

        private static string GetCommandName(string methodName, string customName)
        {
            if (!string.IsNullOrWhiteSpace(customName))
                return customName.StartsWith("@", StringComparison.Ordinal) ? customName.Substring(1) : customName;
            return (methodName.EndsWith("Async", StringComparison.Ordinal) && methodName.Length > 5
                ? methodName.Substring(0, methodName.Length - 5)
                : methodName) + "Command";
        }

        private static string FieldName(string commandName)
            => "_" + char.ToLowerInvariant(commandName[0]) + commandName.Substring(1);

        private static string[] GetGeneratedNames(string commandName, bool includeCancel)
            => includeCancel
                ? new[] { commandName, FieldName(commandName), "Cancel" + commandName }
                : new[] { commandName, FieldName(commandName) };

        private static string FindGeneratedNameConflict(
            INamedTypeSymbol type, IMethodSymbol method, INamedTypeSymbol attributeType, string[] names)
        {
            foreach (var other in type.GetMembers().OfType<IMethodSymbol>())
            {
                if (SymbolEqualityComparer.Default.Equals(method, other)
                    || SymbolEqualityComparer.Default.Equals(method.PartialDefinitionPart, other)
                    || SymbolEqualityComparer.Default.Equals(method.PartialImplementationPart, other))
                    continue;

                foreach (var attribute in other.GetAttributes())
                {
                    if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType))
                        continue;
                    var command = GetCommandName(other.Name,
                        attribute.NamedArguments.FirstOrDefault(p => p.Key == "Name").Value.Value as string);
                    bool includeCancel = attribute.NamedArguments
                        .FirstOrDefault(p => p.Key == "IncludeCancelCommand").Value.Value is true;
                    if (!IsIdentifier(command))
                        continue;
                    var conflict = GetGeneratedNames(command, includeCancel).FirstOrDefault(names.Contains);
                    if (conflict != null)
                        return conflict;
                }
            }
            return null;
        }

        private static IEnumerable<ISymbol> VisibleMembers(
            Compilation compilation, INamedTypeSymbol within, INamedTypeSymbol owner, string name)
        {
            for (var current = owner; current != null; current = current.BaseType)
            {
                var members = current.GetMembers(name);
                if (members.Length != 0)
                    return members.Where(member => compilation.IsSymbolAccessibleWithin(member, within, owner));
            }
            return Enumerable.Empty<ISymbol>();
        }

        private static string BuildCanExecute(CSharpCompilation compilation, INamedTypeSymbol type,
            string name, ITypeSymbol parameterType)
        {
            var members = VisibleMembers(compilation, type, type, name).ToArray();
            var property = members.OfType<IPropertySymbol>().FirstOrDefault(p =>
                p.Type.SpecialType == SpecialType.System_Boolean && IsReadable(compilation, type, type, p));
            if (property != null)
                return (parameterType == null ? "() => " : "_ => ") + MemberAccess(property);

            var methods = members.OfType<IMethodSymbol>()
                .Where(m => !m.IsGenericMethod && m.ReturnType.SpecialType == SpecialType.System_Boolean)
                .ToArray();
            if (parameterType != null)
            {
                var typed = methods.Where(m => m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None
                    && compilation.ClassifyConversion(parameterType, m.Parameters[0].Type).IsImplicit).ToArray();
                var method = typed.FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(parameterType, m.Parameters[0].Type))
                    ?? (typed.Length == 1 ? typed[0] : null);
                if (method != null)
                    return "parameter => " + MemberAccess(method) + "((" +
                        method.Parameters[0].Type.ToDisplayString(QualifiedType) + ")parameter)";
            }

            var parameterless = methods.FirstOrDefault(m => m.Parameters.Length == 0);
            return parameterless == null ? null
                : (parameterType == null ? "() => " : "_ => ") + MemberAccess(parameterless) + "()";
        }

        private static string MemberAccess(ISymbol member)
            => (member.IsStatic ? member.ContainingType.ToDisplayString(QualifiedType) : "this")
                + "." + EscapeIdentifier(member.Name);

        private static bool IsReadable(Compilation compilation, INamedTypeSymbol within,
            INamedTypeSymbol owner, IPropertySymbol property)
            => !property.IsIndexer && property.GetMethod != null
                && compilation.IsSymbolAccessibleWithin(property.GetMethod, within, owner);

        private static string BuildObservedPath(Compilation compilation, INamedTypeSymbol type, string path)
        {
            var notificationType = compilation.GetTypeByMetadataName("System.ComponentModel.INotifyPropertyChanged");
            INamedTypeSymbol owner = type;
            var access = new StringBuilder("this");
            foreach (var segment in path.Split('.'))
            {
                var name = segment.StartsWith("@", StringComparison.Ordinal) ? segment.Substring(1) : segment;
                if (owner == null || !owner.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, notificationType)))
                    return null;
                var property = VisibleMembers(compilation, type, owner, name).OfType<IPropertySymbol>()
                    .FirstOrDefault(p => !p.IsStatic && IsReadable(compilation, type, owner, p));
                if (property == null)
                    return null;
                access.Append('.').Append(EscapeIdentifier(name));
                owner = property.Type as INamedTypeSymbol;
            }
            return access.ToString();
        }

        private static (string Hint, string Text) Emit(Model model)
        {
            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated by Hermes.Generators/>");
            sb.AppendLine("#nullable enable");
            sb.AppendLine("using Hermes;");
            sb.AppendLine();

            string indent = "";
            if (model.Namespace != null)
            {
                sb.AppendLine("namespace " + model.Namespace);
                sb.AppendLine("{");
                indent = "    ";
            }

            foreach (var header in model.Headers)
            {
                sb.AppendLine(indent + header);
                sb.AppendLine(indent + "{");
                indent += "    ";
            }

            AppendCommand(sb, model, indent);

            for (int i = 0; i < model.Headers.Count; i++)
            {
                indent = indent.Substring(0, indent.Length - 4);
                sb.AppendLine(indent + "}");
            }

            if (model.Namespace != null)
                sb.AppendLine("}");

            using (var hash = SHA256.Create())
            {
                var key = Encoding.UTF8.GetBytes(model.TypeKey + "." + model.CommandName);
                var hint = BitConverter.ToString(hash.ComputeHash(key)).Replace("-", "");
                return (hint + ".Commands.g.cs", sb.ToString());
            }
        }

        private static string TimeSpanMs(int ms)
            => "global::System.TimeSpan.FromMilliseconds(" + ms + ")";

        private static void AppendCommand(StringBuilder sb, Model model, string indent)
        {
            string kind;
            if (model.IsAsync)
                kind = model.DebounceMs > 0 ? "DebouncedAsyncDelegateCommand"
                     : model.ThrottleMs > 0 ? "ThrottledAsyncDelegateCommand"
                     : "AsyncDelegateCommand";
            else
                kind = model.DebounceMs > 0 ? "DebouncedDelegateCommand"
                     : model.ThrottleMs > 0 ? "ThrottledDelegateCommand"
                     : "DelegateCommand";

            string commandType = "global::Hermes." + kind
                + (model.ParameterType != null ? "<" + model.ParameterType + ">" : "");

            string field = FieldName(model.CommandName);
            string method = EscapeIdentifier(model.MethodName);
            var parameters = new List<string>();
            if (model.ParameterType != null)
                parameters.Add("parameter");
            if (model.HasCancellationToken)
                parameters.Add("token");

            var execute = model.IsValueTask
                ? "(" + string.Join(", ", parameters) + ") => " + method + "(" + string.Join(", ", parameters) + ").AsTask()"
                : method;
            var args = new List<string> { execute };
            if (model.CanExecute != null)
                args.Add(model.CanExecute);

            if (model.DebounceMs > 0)
            {
                args.Add(TimeSpanMs(model.DebounceMs));
                if (model.MaxWaitMs > 0)
                    args.Add(TimeSpanMs(model.MaxWaitMs));
            }
            else if (model.ThrottleMs > 0)
            {
                args.Add(TimeSpanMs(model.ThrottleMs));
                if (model.ThrottleTrailing)
                    args.Add("true");
            }

            var creation = new StringBuilder();
            creation.Append("new " + commandType + "(" + string.Join(", ", args) + ")");

            foreach (var observed in model.Observed)
                creation.Append(".ObservesProperty(() => " + observed + ")");

            if (model.IsAsync && model.Concurrency != 0)
                creation.Append(".WithConcurrency((global::Hermes.ConcurrencyMode)" + model.Concurrency + ")");

            sb.AppendLine(indent + "private " + commandType + "? " + field + ";");
            sb.AppendLine(indent + "/// <summary>Command generated from <see cref=\"" + model.MethodName + "\"/>.</summary>");
            sb.AppendLine(indent + "public " + commandType + " " + EscapeIdentifier(model.CommandName) + " => " + field + " ??= " + creation + ";");
            if (model.IncludeCancelCommand)
                sb.AppendLine(indent + "public global::System.Windows.Input.ICommand Cancel" + model.CommandName
                    + " => " + EscapeIdentifier(model.CommandName) + ".CancelCommand;");
        }
    }
}
