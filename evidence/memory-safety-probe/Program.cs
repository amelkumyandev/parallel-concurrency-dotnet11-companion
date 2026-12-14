using System.Reflection;

int source = 42;
int* pointer = &source;
#if BOOK_UNGUARDED_CALL
int value = Read(pointer);
#else
int value = unsafe(Read(pointer));
#endif
Assembly assembly = Assembly.GetExecutingAssembly();
bool rulesAttribute = assembly.GetCustomAttributesData().Concat(assembly.ManifestModule.GetCustomAttributesData()).Any(
    metadata => metadata.AttributeType.FullName == "System.Runtime.CompilerServices.MemorySafetyRulesAttribute");
#if BOOK_UPDATED_RULES
if (!rulesAttribute)
    throw new InvalidOperationException("Expected opt-in assembly metadata.");
#else
if (rulesAttribute)
    throw new InvalidOperationException("Unexpected opt-in assembly metadata.");
#endif
if (value != 42)
    throw new InvalidOperationException("The synchronous borrow changed.");
Console.WriteLine($"Preview pointer borrow: {value}; MemorySafetyRulesAttribute={rulesAttribute}");

static unsafe int Read(int* address)
{
    unsafe
    {
        return *address;
    }
}
