using GlitchyEngine.Core;
using GlitchyEngine.Editor;
using GlitchyEngine.Extensions;
using GlitchyEngine.Native;
using GlitchyEngine.Physics;
using GlitchyEngine.Serialization;
using ImGuiNET;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;
using System.Threading;
using System.Xml.Linq;

// This attribute is NOT optional, removing it silently breaks every engine function that takes or returns a bool!
// With runtime marshalling enabled the CLR treats bool in an unmanaged function pointer as a 4-byte Win32 BOOL and checks all of eax,
// but Beef only writes al (1 byte). The upper bytes are garbage, so the result is (almost) always true. Everything would still compile.
// The price: in/ref/out are not allowed in unmanaged signatures of this assembly, which is why the generator emits raw pointers and pins with fixed.
[assembly: DisableRuntimeMarshalling]

namespace GlitchyEngine;

/// <summary>
/// Contains functions pointer to engine functions that can be called form scripts.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe partial struct EngineFunctions
{
}

/// <summary>
/// Provides the interface between engine and scripts.
/// </summary>
internal static unsafe partial class ScriptGlue
{
#region Script Glueing infrastructure

    static ScriptGlue()
    {
        ConfigureDllImportResolver();
    }

    private static void ConfigureDllImportResolver()
    {
        NativeLibrary.SetDllImportResolver(typeof(ScriptGlue).Assembly, ImportResolver);
        // TODO: With this we can actually use the official ImGui.NET-Branch in the future!
        NativeLibrary.SetDllImportResolver(typeof(ImGui).Assembly, ImportResolver);
    }

    /// <summary>
    /// Resolves an import request for the DLL <b>__Internal</b> (<c>[DllImport("__Internal")]</c>) to the current executable file.
    /// This allows calling functions that are part of the native executable (e.g. native libraries we want to use from C# scripts).
    /// </summary>
    private static IntPtr ImportResolver(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName == "__Internal")
        {
            string? mainModuleFileName = Process.GetCurrentProcess().MainModule?.FileName;

            if (mainModuleFileName != null)
                return NativeLibrary.Load(mainModuleFileName);
            
            throw new DllNotFoundException("Failed to resolve import to current executable: Could not find file name of main module.");
        }

        return IntPtr.Zero;
    }

    private static EngineFunctions _engineFunctions;
    
    private static AssemblyLoadContext? _scriptAssemblyContext;

    private static Assembly? _appAssembly;
    
    /// <summary>
    /// Entity script instances
    /// </summary>
    private static readonly Dictionary<UUID, (Entity Entity, Type Type)> EntityScriptInstances = new();

    /// <summary>
    /// Called by the engine to provide a struct containing all functions pointers that can be called from C##
    /// </summary>
    /// <param name="engineFunctions">The struct containing the function pointers to the engine functions.</param>
    [UnmanagedCallersOnly]
    public static void SetEngineFunctions(EngineFunctions* engineFunctions)
    {
        try
        {
            _engineFunctions = *engineFunctions;
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
    }

    /// <summary>
    /// Called by the engine to load the provided assembly (containing user scripts) and optionally debug symbols.
    /// </summary>
    [UnmanagedCallersOnly]
    public static void LoadScriptAssembly(byte* assemblyData, long assemblyLength, byte* pdbData, long pdbLength)
    {
        try
        {
            using UnmanagedMemoryStream assemblyStream = new(assemblyData, assemblyLength);

            using UnmanagedMemoryStream? pdbStream = (pdbData != null) ? new UnmanagedMemoryStream(pdbData, pdbLength) : null;

            LoadAssembly(assemblyStream, pdbStream);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
    }

    /// <summary>
    /// Counter for the number of script contexts that have been created. This allows us to debug and track the number of script contexts that have been created and destroyed.
    /// </summary>
    private static int _contextCounter = 0;

    private static void LoadAssembly(Stream assemblyStream, Stream? pdbStream)
    {
        Debug.Assert(_scriptAssemblyContext == null);
        Debug.Assert(_appAssembly == null);

        // A new AssemblyLoadContext for the script assembly allows us to unload the assembly later.
        _scriptAssemblyContext = new AssemblyLoadContext($"ScriptContext_{Interlocked.Increment(ref _contextCounter)}", true);

        _appAssembly = _scriptAssemblyContext.LoadFromStream(assemblyStream, pdbStream);

        Debug.Assert(_appAssembly != null);
    }

    private static WeakReference? _weakAssemblyRef;
    private static string? _lastAssemblyName;

    /// <summary>
    /// Called by the engine to unload the assembly containing user scripts.
    /// </summary>
    [UnmanagedCallersOnly]
    public static void UnloadScriptAssembly()
    {
        try
        {
            Debug.Assert(EntityScriptInstances.Count == 0, "Can not unload assemblies while entities are still active!");

            // TODO: Should we allow calling unload when we never loaded?
            if (_scriptAssemblyContext == null)
                return;

            _weakAssemblyRef = new WeakReference(_scriptAssemblyContext);
            _lastAssemblyName = _scriptAssemblyContext.Name;
            Debug.WriteLine($"--- Killing {_lastAssemblyName}...");

            // TODO: we should probably have a way to collect and terminate threads. (like a EngineThread override or something)

            _scriptAssemblyContext.Unload();
            _scriptAssemblyContext = null;
            _appAssembly = null;

            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
    }

    /// <summary>
    /// Waits until the old assembly is dead.
    /// </summary>
    [UnmanagedCallersOnly]
    public static void WaitUntilOldAssemblyDead()
    {
        try
        {
            if (_weakAssemblyRef == null)
                return;

            int iterations = 0;

            while (_weakAssemblyRef.IsAlive)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();

                // We must sleep a bit, otherwise we absolutely wreck the debugger.
                Thread.Sleep(10);
                iterations++;
            }
            Debug.WriteLine($"--- {_lastAssemblyName} is now dead after {iterations} garbage collections!");

            _weakAssemblyRef = null;
            _lastAssemblyName = null;
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
    }
    
    /// <summary>
    /// Waits until the old assembly is dead.
    /// </summary>
    private static NativeScriptClassInfo[]? _unsafeClasses;

    [StructLayout(LayoutKind.Sequential, Pack = 0)]
    public struct NativeScriptClassInfo
    {
        public IntPtr Name;
        public Guid Guid;
        public ScriptMethods Methods;
        public bool RunInEditMode;
    }

    [Flags]
    public enum ScriptMethods
    {
        None = 0,
        OnCreate = 0x1,
        OnUpdate = 0x2,
        OnDestroy = 0x4,
        OnCollisionEnter2D = 0x8
    }

    /// <summary>
    /// Called by the engine to receive a list of all script classes.
    /// </summary>
    /// <param name="outBuffer">Pointer to the array of <see cref="NativeScriptClassInfo"/>s</param>
    /// <param name="length">The number of elements in <see cref="outBuffer"/></param>
    /// <remarks>
    /// The array returned by <see cref="outBuffer"/> must be freed using <see cref="FreeScriptClassNames"/>.
    /// </remarks>
    [UnmanagedCallersOnly]
    public static void GetScriptClasses(NativeScriptClassInfo** outBuffer, long* length)
    {
        try
        {
            using var contextualReflection = AssemblyLoadContext.EnterContextualReflection(_appAssembly);

            Debug.Assert(_appAssembly != null);

            Internal_FreeScriptClassNames();

            var types = _appAssembly.GetTypes();

            List<(string Name, Guid Guid, ScriptMethods AvailableMethods, bool runInEditMode)> scriptClasses = new();

            foreach (var type in types)
            {
                if (type.IsSubclassOf(typeof(Entity)))
                {
                    string? name = type.FullName;

                    if (name == null)
                        continue;

                    Guid guid = type.GUID;

                    ScriptMethods methods = ScriptMethods.None;

                    static ScriptMethods HasMethod(Type type, string methodName, ScriptMethods methodFlag)
                    {
                        MethodInfo? methodInfo = null;
                        Type? currentType = type;

                        while (methodInfo == null && currentType != typeof(Entity) && currentType != null)
                        {
                            methodInfo = currentType.GetMethod(methodName,
                                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);

                            currentType = currentType.BaseType;
                        }

                        return methodInfo != null ? methodFlag : ScriptMethods.None;
                    }

                    methods |= HasMethod(type, nameof(Entity.OnCreate), ScriptMethods.OnCreate);
                    methods |= HasMethod(type, nameof(Entity.OnUpdate), ScriptMethods.OnUpdate);
                    methods |= HasMethod(type, nameof(Entity.OnDestroy), ScriptMethods.OnDestroy);
                    methods |= HasMethod(type, nameof(Entity.OnCollisionEnter2D), ScriptMethods.OnCollisionEnter2D);

                    bool runInEditMode = type.HasCustomAttribute<RunInEditModeAttribute>();

                    scriptClasses.Add((name, guid, methods, runInEditMode));
                }
            }

            _unsafeClasses = new NativeScriptClassInfo[scriptClasses.Count];

            for (int i = 0; i < _unsafeClasses.Length; i++)
            {
                _unsafeClasses[i] = new NativeScriptClassInfo()
                {
                    Guid = scriptClasses[i].Guid,
                    Name = Marshal.StringToCoTaskMemUTF8(scriptClasses[i].Name),
                    Methods = scriptClasses[i].AvailableMethods,
                    RunInEditMode = scriptClasses[i].runInEditMode
                };
            }

            *outBuffer = (NativeScriptClassInfo*)Marshal.UnsafeAddrOfPinnedArrayElement(_unsafeClasses, 0);
            *length = _unsafeClasses.Length;
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
    }

    /// <summary>
    /// Called by the engine to free the data allocated by <see cref="GetScriptClasses"/>
    /// </summary>
    [UnmanagedCallersOnly]
    public static void FreeScriptClassNames()
    {
        try
        {
            Internal_FreeScriptClassNames();
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
    }

    private static void Internal_FreeScriptClassNames()
    {
        if (_unsafeClasses == null)
            return;

        foreach (NativeScriptClassInfo info in _unsafeClasses)
        {
            Marshal.FreeCoTaskMem(info.Name);
        }

        _unsafeClasses = null;
    }

    private static readonly AsyncLocal<UUID> _currentEntityId = new ();

    internal static UUID CurrentEntityId => _currentEntityId.Value;

    internal static IntPtr HistorySerializer { get; private set; }

    [UnmanagedCallersOnly]
    public static void ShowEntityEditor(UUID entityId, IntPtr historySerializer)
    {
        try
        {
            HistorySerializer = historySerializer;
            _currentEntityId.Value = entityId;
            (Entity entity, Type type) = EntityScriptInstances[entityId];
            EntityEditor.ShowEntityEditor(entity);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
        finally
        {
            _currentEntityId.Value = UUID.Zero;
            HistorySerializer = IntPtr.Zero;
        }
    }

    [UnmanagedCallersOnly]
    public static void EntityEditor_UndoHistorizedCommand(UUID entityId, IntPtr historySerializer, IntPtr serializedObject)
    {
        try
        {
            HistorySerializer = historySerializer;

            Entity? entity = null;
            if (entityId != UUID.Zero)
            {
                _currentEntityId.Value = entityId;
                (entity, _) = EntityScriptInstances[entityId];
            }

            EntityEditor.UndoHistorizedCommand(entity, serializedObject);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
        finally
        {
            _currentEntityId.Value = UUID.Zero;
            HistorySerializer = IntPtr.Zero;
        }
    }

    [UnmanagedCallersOnly]
    public static void EntityEditor_RedoHistorizedCommand(UUID entityId, IntPtr historySerializer, IntPtr serializedObject)
    {
        try
        {
            HistorySerializer = historySerializer;

            Entity? entity = null;
            if (entityId != UUID.Zero)
            {
                _currentEntityId.Value = entityId;
                (entity, _) = EntityScriptInstances[entityId];
            }

            EntityEditor.RedoHistorizedCommand(entity, serializedObject);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
        finally
        {
            _currentEntityId.Value = UUID.Zero;
            HistorySerializer = IntPtr.Zero;
        }
    }

    [UnmanagedCallersOnly]
    public static void InvokeEntityOnCreate(UUID entityId)
    {
        try
        {
            _currentEntityId.Value = entityId;
            (Entity entity, Type type) = EntityScriptInstances[entityId];
            entity.OnCreate();
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
        finally
        {
            _currentEntityId.Value = UUID.Zero;
        }
    }
    
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static void InvokeEntityOnUpdate(UUID entityId, float deltaTime)
    {
        try
        {
            _currentEntityId.Value = entityId;
            (Entity entity, Type type) = EntityScriptInstances[entityId];
            entity.OnUpdate(deltaTime);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
        finally
        {
            _currentEntityId.Value = UUID.Zero;
        }
    }
    
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static void InvokeEntityOnCollisionEnter2D(UUID entityId, Collision2D collision)
    {
        try
        {
            _currentEntityId.Value = entityId;
            (Entity entity, Type type) = EntityScriptInstances[entityId];
            entity.OnCollisionEnter2D(collision);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
        finally
        {
            _currentEntityId.Value = UUID.Zero;
        }
    }

    [UnmanagedCallersOnly]
    public static void InvokeEntityOnDestroy(UUID entityId, byte callDestroy)
    {
        try
        {
            _currentEntityId.Value = entityId;
            if (EntityScriptInstances.Remove(entityId, out var match) && callDestroy > 0)
            {
                match.Entity.OnDestroy();
            }
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
        finally
        {
            _currentEntityId.Value = UUID.Zero;
        }
    }

    internal static Type? GetTypeFromNativeString(byte* fullTypeName)
    {
        if (fullTypeName == null)
            return null;

        using var _ = AssemblyLoadContext.EnterContextualReflection(_appAssembly);

        Debug.Assert(_appAssembly != null);

        string? typeName = Marshal.PtrToStringUTF8((IntPtr)fullTypeName);

        Debug.Assert(typeName != null);

        return _appAssembly.GetType(typeName);
    }

    [UnmanagedCallersOnly]
    public static void CreateScriptInstance(UUID entityId, byte* scriptClassName)
    {
        try
        {
            _currentEntityId.Value = entityId;
            Type? scriptType = GetTypeFromNativeString(scriptClassName);

            Debug.Assert(scriptType != null, "Script class Type not found.");

            Entity? scriptInstance = ActivatorExtension.CreateEngineObject(scriptType, entityId) as Entity;

            Debug.Assert(scriptInstance != null, "Failed to create script instance.");

            EntityScriptInstances.Add(entityId, (scriptInstance, scriptType));
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
        finally
        {
            _currentEntityId.Value = UUID.Zero;
        }
    }

    struct ComponentFunctionPointers
    {
        public delegate* unmanaged[Cdecl]<UUID, void> AddComponent;
        public delegate* unmanaged[Cdecl]<UUID, EngineResult> HasComponent;
        public delegate* unmanaged[Cdecl]<UUID, void> RemoveComponent;
    }

    private static readonly Dictionary<Type, ComponentFunctionPointers> ComponentTypeFunctions = new();

    [UnmanagedCallersOnly]
    public static void RegisterComponentType(byte* fullComponentTypeName,
        delegate* unmanaged[Cdecl]<UUID, void> addComponent,
        delegate* unmanaged[Cdecl]<UUID, EngineResult> hasComponent,
        delegate* unmanaged[Cdecl]<UUID, void> removeComponent)
    {
        try
        {
            string? beefComponentTypeName = Marshal.PtrToStringUTF8((IntPtr)fullComponentTypeName);

            if (beefComponentTypeName == null)
                return;

            foreach(Type componentType in TypeExtension.FindDerivedTypes(typeof(Component)))
            {
                if (!componentType.TryGetCustomAttribute(out EngineClassAttribute mapping) ||
                    mapping.EngineClassName != beefComponentTypeName) continue;
            
                ComponentTypeFunctions[componentType] = new ComponentFunctionPointers
                {
                    AddComponent = addComponent,
                    HasComponent = hasComponent,
                    RemoveComponent = removeComponent
                };

                return;
            }

            Log.Error($"Failed to register component type \"{beefComponentTypeName}\": No matching component class found.");
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
    }
    
    #region EntitySerializer

    [UnmanagedCallersOnly]
    public static void CreateSerializationContext(IntPtr engineSerializer)
    {
        try
        {
            EntitySerializer.CreateSerializationContext(engineSerializer);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
    }

    [UnmanagedCallersOnly]
    public static void DestroySerializationContext(IntPtr engineSerializer)
    {
        try
        {
            EntitySerializer.DestroySerializationContext(engineSerializer);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
    }
    
    [UnmanagedCallersOnly]
    public static void EntitySerializer_Serialize(UUID entityId, IntPtr engineObject, IntPtr engineSerializer)
    {
        try
        {
            _currentEntityId.Value = entityId;
            if (!EntityScriptInstances.TryGetValue(entityId, out var match))
                return;

            EntitySerializer.Serialize(match.Entity, engineObject, engineSerializer);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
        finally
        {
            _currentEntityId.Value = UUID.Zero;
        }
    }
    
    [UnmanagedCallersOnly]
    public static void EntitySerializer_Deserialize(UUID entityId, IntPtr engineObject, IntPtr engineSerializer)
    {
        try
        {
            _currentEntityId.Value = entityId;
            if (!EntityScriptInstances.TryGetValue(entityId, out var match))
                return;

            EntitySerializer.Deserialize(match.Entity, engineObject, engineSerializer);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
        finally
        {
            _currentEntityId.Value = UUID.Zero;
        }
    }
    
    [UnmanagedCallersOnly]
    public static void EntitySerializer_SerializeStaticFields(byte* fullTypeName, IntPtr engineObject, IntPtr engineSerializer)
    {
        try
        {
            Type? type = GetTypeFromNativeString(fullTypeName);
            Debug.Assert(type != null);

            EntitySerializer.SerializeStaticFields(type, engineObject, engineSerializer);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
    }
    
    [UnmanagedCallersOnly]
    public static void EntitySerializer_DeserializeStaticFields(byte* fullTypeName, IntPtr engineObject, IntPtr engineSerializer)
    {
        try
        {
            Type? type = GetTypeFromNativeString(fullTypeName);
            Debug.Assert(type != null);

            EntitySerializer.DeserializeStaticFields(type, engineObject, engineSerializer);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
    }

    [UnmanagedCallersOnly]
    public static void EntitySerializer_FinishSerialization(IntPtr engineSerializer)
    {
        try
        {
            EntitySerializer.FinishSerialization(engineSerializer);
        }
        catch (Exception e)
        {
            Log.Exception(e);
        }
    }

    #endregion EntitySerializer

    #endregion

    #region Custom engine call implementations

    public static void Entity_AddComponent(UUID entityId, Type componentType)
    {
        ComponentTypeFunctions[componentType].AddComponent(entityId);
    }

    public static bool Entity_HasComponent(UUID entityId, Type componentType)
    {
        EngineResult returnValue = ComponentTypeFunctions[componentType].HasComponent(entityId);
        EngineErrors.ThrowIfError(returnValue);
        return returnValue == EngineResult.Ok;
    }
    
    public static void Entity_RemoveComponent(UUID entityId, Type componentType)
    {
        ComponentTypeFunctions[componentType].RemoveComponent(entityId);
    }

    public static void Entity_GetScriptInstance(UUID entityId, out Entity? instance)
    {
        // We currently can implement this method here, because we only have C# scripts.
        // If we ever need to do something to interop with other script languages, then this would probably need to communicate with the engine.
        if (EntityScriptInstances.TryGetValue(entityId, out var match))
        {
            instance = match.Entity;
        }
        else
        {
            instance = null;
        }
    }

    /// <summary>
    /// Layout stand-in to get a reference to the contents of a boxed value type via <see cref="Unsafe.As{T}(object)"/>.
    /// Never instantiated.
    /// </summary>
    private sealed class RawData
    {
        public byte Data;
    }

    public static void Serialization_SerializeField(IntPtr serializationContext, SerializationType type, string fieldName, object? valueObject, string? fullTypeName)
    {
        StringView fieldNameConverted;
        {
            int maxByteCount = Encoding.UTF8.GetMaxByteCount(fieldName.Length);
            byte* pointer = stackalloc byte[checked(maxByteCount + 1)];
            int bytes = Encoding.UTF8.GetBytes((ReadOnlySpan<char>)fieldName, new Span<byte>(pointer, maxByteCount));
            pointer[bytes] = 0;
            fieldNameConverted = new StringView(pointer, bytes);
        }

        StringView fullTypeNameConverted = new StringView();
        if (fullTypeName != null)
        {
            int maxByteCount = Encoding.UTF8.GetMaxByteCount(fullTypeName.Length);
            byte* pointer = stackalloc byte[checked(maxByteCount + 1)];
            int bytes = Encoding.UTF8.GetBytes((ReadOnlySpan<char>)fullTypeName, new Span<byte>(pointer, maxByteCount));
            pointer[bytes] = 0;
            fullTypeNameConverted = new StringView(pointer, bytes);
        }

        switch (type)
        {
            case SerializationType.String:
            case SerializationType.Enum:
                bool onHeap = false;
                StringView nativeString = new StringView();

                if (valueObject is string stringValue)
                {
                    int maxByteCount = Encoding.UTF8.GetMaxByteCount(stringValue.Length);
                    int actualByteCount = checked(maxByteCount + 1);

                    onHeap = actualByteCount > 256;

                    byte* pointer;
                    if (!onHeap)
                    {
                        byte* pointer2 = stackalloc byte[actualByteCount];
                        pointer = pointer2;
                    }
                    else
                    {
                        pointer = (byte*)NativeMemory.Alloc((nuint)actualByteCount);
                    }

                    int bytes = Encoding.UTF8.GetBytes((ReadOnlySpan<char>)stringValue, new Span<byte>(pointer, maxByteCount));
                    pointer[bytes] = 0;
                    nativeString = new StringView(pointer, bytes);
                }
                
                _engineFunctions.Serialization_SerializeField((void*)serializationContext, type, &fieldNameConverted, &nativeString, &fullTypeNameConverted);
                
                if (onHeap)
                    StringView.FreeNativeMemory(nativeString);
                break;
            default:
                if (valueObject is not null)
                {
                    // valueObject is a boxed value type. An object reference points to the method table pointer, the boxed value starts right behind it.
                    // That's exactly where the first field of RawData lives, so reinterpreting the box gives us a reference to the first byte of the value.
                    // We have to pin it: During the native call this thread is in preemptive mode and a GC is free to move the box.
                    fixed (byte* valueRef = &Unsafe.As<RawData>(valueObject).Data)
                    {
                        _engineFunctions.Serialization_SerializeField((void*)serializationContext, type, &fieldNameConverted, valueRef, &fullTypeNameConverted);
                    }
                }
                break;
        }
    }

    public static void Serialization_SerializeValueType<T>(IntPtr serializationContext, SerializationType type, string fieldName, in T value, string? fullTypeName) where T : unmanaged
    {
        StringView fieldNameConverted;
        {
            int maxByteCount = Encoding.UTF8.GetMaxByteCount(fieldName.Length);
            byte* pointer = stackalloc byte[checked(maxByteCount + 1)];
            int bytes = Encoding.UTF8.GetBytes((ReadOnlySpan<char>)fieldName, new Span<byte>(pointer, maxByteCount));
            pointer[bytes] = 0;
            fieldNameConverted = new StringView(pointer, bytes);
        }

        StringView fullTypeNameConverted = new StringView();
        if (fullTypeName != null)
        {
            int maxByteCount = Encoding.UTF8.GetMaxByteCount(fullTypeName.Length);
            byte* pointer = stackalloc byte[checked(maxByteCount + 1)];
            int bytes = Encoding.UTF8.GetBytes((ReadOnlySpan<char>)fullTypeName, new Span<byte>(pointer, maxByteCount));
            pointer[bytes] = 0;
            fullTypeNameConverted = new StringView(pointer, bytes);
        }

        fixed (T* valuePtr = &value)
        {
            _engineFunctions.Serialization_SerializeField((void*)serializationContext, type, &fieldNameConverted, valuePtr, &fullTypeNameConverted);
        }
    }

    #endregion Custom engine call implementations
}
