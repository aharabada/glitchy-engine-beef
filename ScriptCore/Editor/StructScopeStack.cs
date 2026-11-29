using System;
using System.Collections.Generic;
using System.Text;

namespace GlitchyEngine.Editor;

internal class StructScopeStack
{
    private Stack<string> _structScope = new();

    private string _currentStructScopeName = "";

    public string CurrentScopeName => _currentStructScopeName;

    public void PushScope(string name)
    {
        _structScope.Push(name);

        _currentStructScopeName += $"{name}.";
    }

    public void PopScope()
    {
        string scopeToRemove = _structScope.Pop();
        _currentStructScopeName = _currentStructScopeName.Remove(_currentStructScopeName.Length - scopeToRemove.Length - 1);
    }

    public string GetCompleteFieldName(string fieldName)
    {
        return $"{CurrentScopeName}{fieldName}";
    }
}
