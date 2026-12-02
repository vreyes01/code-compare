namespace CodeCompare.Core.Text;

/// <summary>Catalogue of the languages known to the comparer, looked up by file name / extension.</summary>
public static class LanguageRegistry
{
    private static readonly StringDelimiter Dq = new("\"", "\"");
    private static readonly StringDelimiter Sq = new("'", "'");
    private static readonly StringDelimiter Bt = new("`", "`", '\\', Multiline: true);
    private static readonly StringDelimiter DqSql = new("\"", "\"", '\0', false, true);
    private static readonly StringDelimiter SqSql = new("'", "'", '\0', false, true);
    private static readonly StringDelimiter SqNoEscape = new("'", "'", '\0');
    private static readonly StringDelimiter TripleDq = new("\"\"\"", "\"\"\"", '\\', true);
    private static readonly StringDelimiter TripleSq = new("'''", "'''", '\\', true);

    private static readonly BlockComment CBlock = new("/*", "*/");
    private static readonly BlockComment HtmlBlock = new("<!--", "-->");

    private static readonly List<LanguageDefinition> All = Build();
    private static readonly Dictionary<string, LanguageDefinition> ByExtension = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, LanguageDefinition> ByFileName = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, LanguageDefinition> ById = new(StringComparer.OrdinalIgnoreCase);

    static LanguageRegistry()
    {
        foreach (var lang in All)
        {
            ById[lang.Id] = lang;
            foreach (var ext in lang.Extensions) ByExtension.TryAdd(ext.TrimStart('.'), lang);
            foreach (var name in lang.FileNames) ByFileName.TryAdd(name, lang);
        }
    }

    /// <summary>Plain text: no comments at all.</summary>
    public static LanguageDefinition PlainText { get; } = new("text", "Texto plano") { Extensions = new[] { "txt", "log", "csv", "tsv" } };

    public static IReadOnlyList<LanguageDefinition> Languages => All;

    public static LanguageDefinition? GetById(string? id) => id is not null && ById.TryGetValue(id, out var l) ? l : null;

    /// <summary>Returns the language for a file name, or null when the extension is unknown.</summary>
    public static LanguageDefinition? Find(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return null;
        string name = Path.GetFileName(fileName);
        if (ByFileName.TryGetValue(name, out var byName)) return byName;

        string ext = Path.GetExtension(name).TrimStart('.');
        if (ext.Length > 0 && ByExtension.TryGetValue(ext, out var byExt)) return byExt;

        // "foo.cs.orig", "Class.cs~" and similar backup suffixes
        string stem = Path.GetFileNameWithoutExtension(name);
        if (stem.Contains('.') && (ext is "orig" or "bak" or "rej" or "tmp" or "base" or "local" or "remote" or "BASE" or "LOCAL" or "REMOTE"))
            return Find(stem);

        return null;
    }

    private static List<LanguageDefinition> Build()
    {
        var list = new List<LanguageDefinition>();

        LanguageDefinition CLike(string id, string name, string[] ext, params StringDelimiter[] strings) =>
            new(id, name)
            {
                Extensions = ext,
                LineComments = new[] { "//" },
                BlockComments = new[] { CBlock },
                Strings = strings.Length > 0 ? strings : new[] { Dq, Sq },
            };

        LanguageDefinition Hash(string id, string name, string[] ext, string[]? fileNames = null, params StringDelimiter[] strings) =>
            new(id, name)
            {
                Extensions = ext,
                FileNames = fileNames ?? Array.Empty<string>(),
                LineComments = new[] { "#" },
                Strings = strings.Length > 0 ? strings : new[] { Dq, Sq },
            };

        // C family
        list.Add(CLike("csharp", "C#", new[] { "cs", "csx" },
            new StringDelimiter("$@\"", "\"", '\0', true, true),
            new StringDelimiter("@$\"", "\"", '\0', true, true),
            new StringDelimiter("@\"", "\"", '\0', true, true),
            TripleDq, Dq, Sq));
        list.Add(CLike("c", "C", new[] { "c", "h" }));
        list.Add(CLike("cpp", "C++", new[] { "cpp", "cc", "cxx", "hpp", "hh", "hxx", "ino", "inl", "ipp", "tpp" }));
        list.Add(CLike("objc", "Objective-C", new[] { "m", "mm" }));
        list.Add(CLike("java", "Java", new[] { "java" }, TripleDq, Dq, Sq));
        list.Add(CLike("kotlin", "Kotlin", new[] { "kt", "kts" }, TripleDq, Dq, Sq));
        list.Add(CLike("scala", "Scala", new[] { "scala", "sc", "sbt" }, TripleDq, Dq, Sq));
        list.Add(CLike("groovy", "Groovy", new[] { "groovy", "gradle", "gvy" }, TripleDq, TripleSq, Dq, Sq));
        list.Add(CLike("go", "Go", new[] { "go" }, Bt, Dq, Sq));
        list.Add(CLike("rust", "Rust", new[] { "rs" }, Dq, Sq).WithNested());
        list.Add(CLike("swift", "Swift", new[] { "swift" }, TripleDq, Dq).WithNested());
        list.Add(CLike("dart", "Dart", new[] { "dart" }, TripleDq, TripleSq, Dq, Sq));
        list.Add(CLike("js", "JavaScript", new[] { "js", "mjs", "cjs", "jsx" }, Bt, Dq, Sq));
        list.Add(CLike("ts", "TypeScript", new[] { "ts", "tsx", "mts", "cts" }, Bt, Dq, Sq));
        list.Add(CLike("json", "JSON", new[] { "json", "jsonc", "json5", "webmanifest", "code-workspace" }, Dq));
        list.Add(CLike("php", "PHP", new[] { "php", "phtml", "php5" }, Dq, Sq).WithHash());
        list.Add(CLike("proto", "Protocol Buffers", new[] { "proto" }, Dq, Sq));
        list.Add(CLike("glsl", "Shader (HLSL/GLSL)", new[] { "hlsl", "glsl", "shader", "fx", "cginc", "vert", "frag", "compute" }, Dq));
        list.Add(CLike("solidity", "Solidity", new[] { "sol" }, Dq, Sq));
        list.Add(CLike("zig", "Zig", new[] { "zig" }, Dq, Sq));
        list.Add(CLike("fsharp", "F#", new[] { "fs", "fsx", "fsi" }, TripleDq, Dq).WithFSharp());
        list.Add(CLike("verilog", "Verilog/SystemVerilog", new[] { "v", "sv", "svh" }, Dq));
        list.Add(CLike("terraform", "Terraform", new[] { "tf", "tfvars", "hcl" }, Dq).WithHash());
        list.Add(CLike("less", "LESS/SCSS", new[] { "less", "scss", "sass" }, Dq, Sq));
        list.Add(new LanguageDefinition("css", "CSS") { Extensions = new[] { "css" }, BlockComments = new[] { CBlock }, Strings = new[] { Dq, Sq } });

        // Hash-comment languages
        list.Add(new LanguageDefinition("python", "Python")
        {
            Extensions = new[] { "py", "pyw", "pyi", "pyx", "gyp", "gypi" },
            LineComments = new[] { "#" },
            Strings = new[] { TripleDq, TripleSq, Dq, Sq },
        });
        list.Add(Hash("ruby", "Ruby", new[] { "rb", "rake", "gemspec", "ru", "erb" }, new[] { "Rakefile", "Gemfile", "Podfile", "Vagrantfile" }));
        list.Add(Hash("shell", "Shell", new[] { "sh", "bash", "zsh", "fish", "ksh", "bashrc", "zshrc", "profile" }, new[] { ".bashrc", ".zshrc", ".profile" }, Dq, SqNoEscape));
        list.Add(Hash("perl", "Perl", new[] { "pl", "pm", "t" }));
        list.Add(Hash("r", "R", new[] { "r", "rmd" }));
        list.Add(Hash("yaml", "YAML", new[] { "yml", "yaml" }, null, Dq, SqSql));
        list.Add(Hash("toml", "TOML", new[] { "toml" }, new[] { "Cargo.lock", "Pipfile" }, TripleDq, Dq, SqNoEscape));
        list.Add(Hash("docker", "Dockerfile", new[] { "dockerfile" }, new[] { "Dockerfile", "Containerfile" }));
        list.Add(Hash("make", "Makefile", new[] { "mk", "mak" }, new[] { "Makefile", "makefile", "GNUmakefile" }, Dq, Sq));
        list.Add(Hash("cmake", "CMake", new[] { "cmake" }, new[] { "CMakeLists.txt" }, Dq));
        list.Add(Hash("elixir", "Elixir", new[] { "ex", "exs" }, null, TripleDq, Dq, Sq));
        list.Add(Hash("nim", "Nim", new[] { "nim", "nims" }, null, Dq));
        list.Add(Hash("graphql", "GraphQL", new[] { "graphql", "gql" }, null, TripleDq, Dq));
        list.Add(Hash("gitignore", "Git config", new[] { "gitignore", "gitattributes", "dockerignore", "editorconfig", "env" }, new[] { ".gitignore", ".gitattributes", ".dockerignore", ".editorconfig", ".env" }, Dq, Sq));
        list.Add(Hash("julia", "Julia", new[] { "jl" }, null, TripleDq, Dq).WithJulia());
        list.Add(new LanguageDefinition("powershell", "PowerShell")
        {
            Extensions = new[] { "ps1", "psm1", "psd1" },
            LineComments = new[] { "#" },
            BlockComments = new[] { new BlockComment("<#", "#>") },
            Strings = new[] { new StringDelimiter("@\"", "\"@", '\0', true), new StringDelimiter("@'", "'@", '\0', true), new StringDelimiter("\"", "\"", '`'), SqSql },
        });
        list.Add(new LanguageDefinition("ini", "INI")
        {
            Extensions = new[] { "ini", "cfg", "conf", "properties", "editorconfig", "reg" },
            LineComments = new[] { ";", "#" },
            Strings = new[] { Dq },
        });

        // Dash-comment languages
        list.Add(new LanguageDefinition("sql", "SQL")
        {
            Extensions = new[] { "sql", "psql", "plsql", "tsql", "ddl" },
            LineComments = new[] { "--" },
            BlockComments = new[] { CBlock },
            Strings = new[] { SqSql, DqSql },
        });
        list.Add(new LanguageDefinition("lua", "Lua")
        {
            Extensions = new[] { "lua" },
            LineComments = new[] { "--" },
            BlockComments = new[] { new BlockComment("--[==[", "]==]"), new BlockComment("--[=[", "]=]"), new BlockComment("--[[", "]]") },
            Strings = new[] { new StringDelimiter("[[", "]]", '\0', true), Dq, Sq },
        });
        list.Add(new LanguageDefinition("haskell", "Haskell")
        {
            Extensions = new[] { "hs", "lhs" },
            LineComments = new[] { "--" },
            BlockComments = new[] { new BlockComment("{-", "-}") },
            NestedBlockComments = true,
            Strings = new[] { Dq },
        });

        // Markup
        list.Add(new LanguageDefinition("html", "HTML")
        {
            Extensions = new[] { "html", "htm", "xhtml", "vue", "svelte", "cshtml", "razor", "aspx", "ascx", "master", "jsp" },
            BlockComments = new[] { HtmlBlock },
        });
        list.Add(new LanguageDefinition("xml", "XML")
        {
            Extensions = new[] { "xml", "xaml", "axaml", "csproj", "vbproj", "fsproj", "props", "targets", "sln", "slnx", "config", "resx", "svg", "xsd", "xsl", "xslt", "plist", "nuspec", "manifest", "wsdl", "ui", "storyboard", "vcxproj", "filters" },
            BlockComments = new[] { HtmlBlock },
        });
        list.Add(new LanguageDefinition("markdown", "Markdown")
        {
            Extensions = new[] { "md", "markdown", "mdx" },
            BlockComments = new[] { HtmlBlock },
        });

        // Others
        list.Add(new LanguageDefinition("vb", "Visual Basic")
        {
            Extensions = new[] { "vb", "vbs", "bas", "cls", "frm" },
            LineComments = new[] { "'" },
            LineStartComments = new[] { "REM " },
            Strings = new[] { DqSql },
            CaseInsensitiveKeywords = true,
        });
        list.Add(new LanguageDefinition("batch", "Batch")
        {
            Extensions = new[] { "bat", "cmd" },
            LineStartComments = new[] { "REM ", "::" },
            Strings = new[] { new StringDelimiter("\"", "\"", '\0') },
            CaseInsensitiveKeywords = true,
        });
        list.Add(new LanguageDefinition("pascal", "Pascal/Delphi")
        {
            Extensions = new[] { "pas", "pp", "dpr", "dfm", "lpr" },
            LineComments = new[] { "//" },
            BlockComments = new[] { new BlockComment("{", "}"), new BlockComment("(*", "*)") },
            Strings = new[] { SqSql },
        });
        list.Add(new LanguageDefinition("lisp", "Lisp/Clojure/Scheme")
        {
            Extensions = new[] { "lisp", "cl", "el", "clj", "cljs", "cljc", "edn", "scm", "ss", "rkt" },
            LineComments = new[] { ";" },
            Strings = new[] { Dq },
        });
        list.Add(new LanguageDefinition("asm", "Ensamblador")
        {
            Extensions = new[] { "asm", "s", "nasm", "inc" },
            LineComments = new[] { ";", "#", "//" },
            BlockComments = new[] { CBlock },
            Strings = new[] { Dq, Sq },
        });
        list.Add(new LanguageDefinition("erlang", "Erlang")
        {
            Extensions = new[] { "erl", "hrl" },
            LineComments = new[] { "%" },
            Strings = new[] { Dq, Sq },
        });
        list.Add(new LanguageDefinition("matlab", "MATLAB/Octave")
        {
            Extensions = new[] { "mat", "octave" },
            LineComments = new[] { "%", "#" },
            BlockComments = new[] { new BlockComment("%{", "%}") },
            Strings = new[] { SqSql, DqSql },
        });
        list.Add(new LanguageDefinition("fortran", "Fortran")
        {
            Extensions = new[] { "f", "f90", "f95", "f03", "for" },
            LineComments = new[] { "!" },
            Strings = new[] { SqSql, DqSql },
        });
        list.Add(new LanguageDefinition("tex", "LaTeX")
        {
            Extensions = new[] { "tex", "sty", "bib" },
            LineComments = new[] { "%" },
        });

        return list;
    }

    // Small fluent helpers used while building the table above.
    private static LanguageDefinition WithNested(this LanguageDefinition l) => Clone(l, nested: true);
    private static LanguageDefinition WithHash(this LanguageDefinition l) => Clone(l, extraLine: "#");
    private static LanguageDefinition WithFSharp(this LanguageDefinition l) =>
        Clone(l, extraBlock: new BlockComment("(*", "*)"));
    private static LanguageDefinition WithJulia(this LanguageDefinition l) =>
        Clone(l, extraBlock: new BlockComment("#=", "=#"), nested: true);

    private static LanguageDefinition Clone(LanguageDefinition l, bool nested = false, string? extraLine = null, BlockComment? extraBlock = null)
    {
        var lines = extraLine is null ? l.LineComments : l.LineComments.Append(extraLine).ToArray();
        var blocks = extraBlock is null ? l.BlockComments : l.BlockComments.Append(extraBlock).ToArray();
        return new LanguageDefinition(l.Id, l.Name)
        {
            Extensions = l.Extensions,
            FileNames = l.FileNames,
            LineComments = lines,
            LineStartComments = l.LineStartComments,
            BlockComments = blocks,
            NestedBlockComments = nested || l.NestedBlockComments,
            Strings = l.Strings,
            CaseInsensitiveKeywords = l.CaseInsensitiveKeywords,
        };
    }
}
