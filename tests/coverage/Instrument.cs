using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Pdb;
using Mono.Cecil.Rocks;

// Instrument only the test copy. A write of 1 is idempotent across threads.
// No external runtime dependencies are added to the assembly under test.
public static class Instrument
{
    public static void Build(string input, string output, string index)
    {
        var options = new ReaderParameters {
            ReadSymbols = true, SymbolReaderProvider = new NativePdbReaderProvider()
        };
        using (var assembly = AssemblyDefinition.ReadAssembly(input, options))
        {
            var module = assembly.MainModule;
            var probe = new TypeDefinition("Tests", "LineProbe", TypeAttributes.Public |
                TypeAttributes.Abstract | TypeAttributes.Sealed, module.TypeSystem.Object);
            var hits = new FieldDefinition("Hits", FieldAttributes.Public | FieldAttributes.Static,
                new ArrayType(module.TypeSystem.Byte));
            probe.Fields.Add(hits);
            var lines = new List<string>();
            foreach (var type in module.GetTypes())
                foreach (var method in type.Methods)
                    if (method.HasBody && method.DebugInformation.HasSequencePoints)
                        Insert(method, hits, lines);
            if (lines.Count == 0) throw new InvalidDataException("Missing source symbols");
            module.Types.Add(probe);
            var init = new MethodDefinition(".cctor", MethodAttributes.Static | MethodAttributes.Private |
                MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void);
            probe.Methods.Add(init);
            var il = init.Body.GetILProcessor();
            il.Emit(OpCodes.Ldc_I4, lines.Count);
            il.Emit(OpCodes.Newarr, module.TypeSystem.Byte);
            il.Emit(OpCodes.Stsfld, hits);
            il.Emit(OpCodes.Ret);
            File.WriteAllLines(index, lines);
            assembly.Write(output);
        }
    }

    private static void Insert(MethodDefinition method, FieldDefinition hits, List<string> lines)
    {
        var body = method.Body;
        var byOffset = body.Instructions.ToDictionary(i => i.Offset);
        var il = body.GetILProcessor();
        body.SimplifyMacros();
        foreach (var point in method.DebugInformation.SequencePoints)
        {
            if (point.IsHidden || point.StartLine <= 0) continue;
            string path = point.Document.Url;
            if (!String.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "src",
                    StringComparison.OrdinalIgnoreCase)) continue;
            // Preserve the original instruction object at every branch target
            // and exception boundary so jumps execute the probe as well.
            var first = byOffset[point.Offset];
            var original = Instruction.Create(OpCodes.Nop);
            original.OpCode = first.OpCode;
            original.Operand = first.Operand;
            first.OpCode = OpCodes.Ldsfld;
            first.Operand = hits;
            il.InsertAfter(first, original);
            il.InsertBefore(original, Instruction.Create(OpCodes.Ldc_I4, lines.Count));
            il.InsertBefore(original, Instruction.Create(OpCodes.Ldc_I4_1));
            il.InsertBefore(original, Instruction.Create(OpCodes.Stelem_I1));
            lines.Add("src/" + Path.GetFileName(path) + ":" + point.StartLine);
        }
        body.OptimizeMacros();
    }
}
