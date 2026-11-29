using GlitchyEngine.World;
using GlitchyEngine.Core;
using GlitchyEngine.Math;
using GlitchyEngine;
using System;
using ImGui;
using GlitchyEngine.Serialization;
using Bon.Integrated;
using GlitchyEngine.Scripting;

namespace GlitchyEditor.History;

class ChangeScriptPropertyCommand : IHistorizableCommand
{
	Scene _scene;
	UUID _entityId;
	SerializedObject _serializedObject;
	
	public this(Scene scene, UUID entityId, SerializedObject serializedObject)
	{
		_scene = scene;
		_entityId = entityId;
		_serializedObject = serializedObject;
	}

	public void Do()
	{
		ScriptEngine.Classes.EntityEditor.RedoHistorizedCommand(_entityId, _serializedObject);
	}

	public void Undo()
	{
		ScriptEngine.Classes.EntityEditor.UndoHistorizedCommand(_entityId, _serializedObject);
	}

	public override void ToString(String strBuffer)
	{
		strBuffer.AppendF($"""
			Command: Change Script Property
				- Scene: {_scene}
				- Entity: {_entityId}
				- SerializedObject: {_serializedObject}
			""");
	}
}
