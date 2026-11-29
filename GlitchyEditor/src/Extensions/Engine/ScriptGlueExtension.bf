using System;
using GlitchyEditor.EditWindows;
using GlitchyEngine.Content;
using GlitchyEngine.Core;
using GlitchyEngine.Serialization;
using GlitchyEditor.History;
using GlitchyEditor;

namespace GlitchyEngine.Scripting;

extension ScriptGlue
{
	static this()
	{
		OnRegisterNativeCalls.Add(new => RegisterExtensionCalls);
	}
	
	[RegisterMethod(IsExtension = true)]
	private static void RegisterExtensionCalls()
	{
	}

	[RegisterCall(EngineResultAsBool = true, IsExtension = true)]
	static EngineResult ImGuiExtension_ShowAssetDropTarget(ref AssetHandle assetHandle)
	{
		return ComponentEditWindow.ShowAssetDropTarget(ref assetHandle) ? .Ok : .False;
	}
	
	[RegisterCall(IsExtension = true), CallingConvention(.Cdecl)]
	static void ImGuiExtension_ListElementGrabber()
	{
		ImGui.ImGui.ListElementGrabber();
	}

	/// Creates a ChangeScriptPropertyCommand for the given serialized undo/redo data and puts it into the history (without executing it!).
	[RegisterCall(IsExtension = true), CallingConvention(.Cdecl)]
	static EngineResult Editor_CreateUndoEvent(UUID entityId, void* serializedObjectPtr)
	{
		SerializedObject serializedObject = Internal.UnsafeCastToObject(serializedObjectPtr) as SerializedObject;

		if (serializedObject == null)
		{
			SetExceptionMessage("SerializedObject must not be null.");
			return .ArgumentError;
		}

		ChangeScriptPropertyCommand command = new .(ScriptEngine.Context, entityId, serializedObject);

		Editor.Instance.HistoryManager.Historize(command);

		return .Ok;
	}
}
