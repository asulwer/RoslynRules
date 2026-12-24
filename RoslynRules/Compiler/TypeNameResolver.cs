using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace RoslynRules.Compiler
{
    /// <summary>
    /// Converts CLR <see cref="Type"/u003e instances into C#-friendly type name strings.
    /// Handles primitives, generics, arrays, and fully-qualified names.
    /// </summary>
    internal static class TypeNameResolver
    {
        /// <summary>
        /// Returns a C# type name suitable for embedding in generated code.
        /// The name includes the namespace, so it does not depend on using directives.
        /// </summary>
        /// <param name="type">The CLR type.</param>
        /// <returns>C# type name string.</returns>
        public static string GetTypeName(Type type)
        {
            if (type == null)
                throw new ArgumentNullException(nameof(type));

            // Handle C# primitive aliases.
            if (type == typeof(void))  return "void";
            if (type == typeof(string)) return "string";
            if (type == typeof(int))    return "int";
            if (type == typeof(bool))   return "bool";
            if (type == typeof(object)) return "object";
            if (type == typeof(long))   return "long";
            if (type == typeof(double)) return "double";
            if (type == typeof(float))  return "float";
            if (type == typeof(decimal))return "decimal";
            if (type == typeof(char))   return "char";
            if (type == typeof(byte))   return "byte";

            // Handle nullable types before generics so they produce int? not Nullable<int>
            if (Nullable.GetUnderlyingType(type) != null)
            {
                return $"{GetTypeName(Nullable.GetUnderlyingType(type)!)}?";
            }

            // An array of arrays is written from the outside in: int[][,] is an array of int[,].
            if (type.IsArray)
            {
                var ranks = "";
                for (; type.IsArray; type = type.GetElementType()!)
                    ranks += $"[{new string(',', type.GetArrayRank() - 1)}]";
                return GetTypeName(type) + ranks;
            }

            return GetNamedTypeName(type);
        }

        /// <summary>
        /// Writes a type with its namespace, the types it is nested in, and its type arguments. The arguments
        /// of a nested type include those of the types around it: Outer&lt;int&gt;.Inner has one.
        /// </summary>
        private static string GetNamedTypeName(Type type)
        {
            var arguments = type.GetGenericArguments();
            var used = 0;
            var name = new StringBuilder();
            foreach (var part in TypesAround(type).Reverse())
            {
                if (name.Length > 0)
                    name.Append('.');
                else if (!string.IsNullOrEmpty(type.Namespace))
                    name.Append(string.Join('.', type.Namespace.Split('.').Select(Escape))).Append('.');

                name.Append(Escape(part.Name.Split('`')[0]));
                var count = part.GetGenericArguments().Length - used;
                if (count > 0)
                    name.Append('<').AppendJoin(", ", arguments.Skip(used).Take(count).Select(GetTypeName)).Append('>');
                used += count;
            }
            return name.ToString();
        }

        private static IEnumerable<Type> TypesAround(Type? type)
        {
            for (; type is not null; type = type.DeclaringType)
                yield return type;
        }

        // A type or namespace can be called "event" or "record" when it is written as @event.
        private static string Escape(string name) => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;
    }
}
