using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json;

internal static class AsyncIlLab
{
    private static readonly IReadOnlyDictionary<short, OpCode> Opcodes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .DistinctBy(opcode => opcode.Value)
        .ToDictionary(opcode => opcode.Value);

    public static void Print(MethodInfo starter)
    {
        var generated = starter.GetCustomAttribute<AsyncStateMachineAttribute>()
            ?? throw new InvalidOperationException("No compiler-generated async state machine metadata.");
        var moveNext = generated.StateMachineType.GetMethod("MoveNext",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The generated state machine has no MoveNext body.");

        Console.WriteLine($"Starter: {starter.DeclaringType!.Name}::{starter.Name}");
        Dump(starter);
        Console.WriteLine();
        Console.WriteLine($"State machine: {generated.StateMachineType.Name}::MoveNext");
        Dump(moveNext);
    }

    private static void Dump(MethodInfo method)
    {
        MethodBody body = method.GetMethodBody()!;
        byte[] bytes = body.GetILAsByteArray()!;
        using var stream = new MemoryStream(bytes);
        using var reader = new BinaryReader(stream);

        while (stream.Position < stream.Length)
        {
            long offset = stream.Position;
            byte first = reader.ReadByte();
            short value = first == 0xfe
                ? unchecked((short)(0xfe00 | reader.ReadByte()))
                : first;
            OpCode instruction = Opcodes[value];
            string operand = ReadOperand(instruction, method, reader);
            Console.WriteLine($"{Address(offset)}: {instruction.Name}" +
                (operand.Length == 0 ? "" : $" {operand}"));
        }

        foreach (ExceptionHandlingClause clause in body.ExceptionHandlingClauses)
        {
            string handler = clause.Flags == ExceptionHandlingClauseOptions.Clause
                ? $"catch {clause.CatchType!.FullName}"
                : clause.Flags.ToString();
            Console.WriteLine(
                $"EH {Address(clause.TryOffset)}..{Address(clause.TryOffset + clause.TryLength)} " +
                $"{handler} {Address(clause.HandlerOffset)}.." +
                $"{Address(clause.HandlerOffset + clause.HandlerLength)}");
        }
    }

    private static string ReadOperand(OpCode opcode, MethodInfo method, BinaryReader reader)
    {
        switch (opcode.OperandType)
        {
            case OperandType.InlineNone: return "";
            case OperandType.ShortInlineI: return Format(reader.ReadSByte());
            case OperandType.InlineI: return Format(reader.ReadInt32());
            case OperandType.InlineI8: return Format(reader.ReadInt64());
            case OperandType.ShortInlineR: return Format(reader.ReadSingle());
            case OperandType.InlineR: return Format(reader.ReadDouble());
            case OperandType.ShortInlineVar: return Format(reader.ReadByte());
            case OperandType.InlineVar: return Format(reader.ReadUInt16());
            case OperandType.ShortInlineBrTarget:
            {
                int delta = reader.ReadSByte();
                return Address(reader.BaseStream.Position + delta);
            }
            case OperandType.InlineBrTarget:
            {
                int delta = reader.ReadInt32();
                return Address(reader.BaseStream.Position + delta);
            }
            case OperandType.InlineSwitch:
            {
                int[] deltas = new int[reader.ReadInt32()];
                for (int i = 0; i < deltas.Length; i++)
                    deltas[i] = reader.ReadInt32();
                long end = reader.BaseStream.Position;
                return string.Join(", ", deltas.Select(delta => Address(end + delta)));
            }
            case OperandType.InlineString:
                return JsonSerializer.Serialize(method.Module.ResolveString(reader.ReadInt32()));
            case OperandType.InlineSig:
                return $"signature 0x{reader.ReadInt32():X8}";
            case OperandType.InlineField:
            case OperandType.InlineMethod:
            case OperandType.InlineTok:
            case OperandType.InlineType:
            {
                int token = reader.ReadInt32();
                var symbol = method.Module.ResolveMember(token,
                    method.DeclaringType?.GetGenericArguments(), method.GetGenericArguments());
                return symbol switch
                {
                    null => $"0x{token:X8}",
                    Type type => type.Name,
                    _ => $"{symbol.DeclaringType!.Name}::{symbol.Name}"
                };
            }
            default:
                throw new InvalidOperationException($"Unsupported operand {opcode.OperandType}.");
        }
    }

    private static string Address(long offset) => $"IL_{offset:X4}";
    private static string Format<T>(T value) where T : IFormattable =>
        value.ToString(null, CultureInfo.InvariantCulture);
}
