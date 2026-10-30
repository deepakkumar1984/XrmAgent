using System;
using System.Collections.Generic;
using System.Text;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.Registry
{
    public class ToolRegistry : IToolRegistry
    {
        public IReadOnlyList<PluginDescriptor> GetPlugins()
        {
            throw new NotImplementedException();
        }

        public ToolDescriptor GetRequiredTool(string toolName)
        {
            throw new NotImplementedException();
        }

        public IReadOnlyList<ToolDescriptor> GetTools()
        {
            throw new NotImplementedException();
        }
    }
}
