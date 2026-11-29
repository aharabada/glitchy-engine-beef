using System;
using GlitchyEngine.Core;
using System.Diagnostics;
using GlitchyEngine.Serialization;

namespace GlitchyEngine.Scripting;

using internal GlitchyEngine.Scripting;

class EntityEditorWrapper : NewScriptClass
{
	function void ShowEntityEditorFunc(UUID entityId, void* historySerializer);

	function void EntityEditor_Historized_CommandFunc(UUID entityId, void* historySerializer, void* serializedObject);

	private ShowEntityEditorFunc _showEntityEditorFunc;
	private EntityEditor_Historized_CommandFunc _entityEditor_Undo_Historized_CommandFunc;
	private EntityEditor_Historized_CommandFunc _entityEditor_Redo_Historized_CommandFunc;

	[AllowAppend]
	public this() : base("GlitchyEngine.ScriptGlue.ShowEntityEditor", .Empty, .None, false)
	{
		CoreClrHelper.GetFunctionPointerUnmanagedCallersOnly("GlitchyEngine.ScriptGlue, ScriptCore", "ShowEntityEditor", out _showEntityEditorFunc);
		CoreClrHelper.GetFunctionPointerUnmanagedCallersOnly("GlitchyEngine.ScriptGlue, ScriptCore", "EntityEditor_UndoHistorizedCommand", out _entityEditor_Undo_Historized_CommandFunc);
		CoreClrHelper.GetFunctionPointerUnmanagedCallersOnly("GlitchyEngine.ScriptGlue, ScriptCore", "EntityEditor_RedoHistorizedCommand", out _entityEditor_Redo_Historized_CommandFunc);

		Debug.Assert(_showEntityEditorFunc != null);
		Debug.Assert(_entityEditor_Undo_Historized_CommandFunc != null);
	}

	public void ShowEntityEditor(UUID entityId, ScriptInstanceSerializer historySerializer)
	{
		void* serializerPtr = Internal.UnsafeCastToPtr(historySerializer);
		_showEntityEditorFunc(entityId, serializerPtr);
	}

	public void UndoHistorizedCommand(UUID entityId, SerializedObject serializedObject)
	{
		void* serializedObjectPtr = Internal.UnsafeCastToPtr(serializedObject);
		void* serializerPtr = Internal.UnsafeCastToPtr(serializedObject.Serializer);
		_entityEditor_Undo_Historized_CommandFunc(entityId, serializerPtr, serializedObjectPtr);
	}

	public void RedoHistorizedCommand(UUID entityId, SerializedObject serializedObject)
	{
		void* serializedObjectPtr = Internal.UnsafeCastToPtr(serializedObject);
		void* serializerPtr = Internal.UnsafeCastToPtr(serializedObject.Serializer);
		_entityEditor_Redo_Historized_CommandFunc(entityId, serializerPtr, serializedObjectPtr);
	}
}
