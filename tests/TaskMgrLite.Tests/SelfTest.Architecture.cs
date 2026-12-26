using System.Reflection;
using System.Text;

namespace TaskMgrLite.Core;

/// <summary>
/// 分层守卫：Core 是纯逻辑层，不允许引用任何 UI 类型。
///
/// 用反射而不是扫源码：泛型实参、私有字段、事件处理器这些引用在文本里不显眼，
/// 反射看到的则是编译器真正绑定上的类型，换命名空间或加别名都绕不过去。
/// </summary>
public static partial class SelfTest
{
    private static void CoreDoesNotReferenceUiTypes()
    {
        var offenders = new StringBuilder();

        // 生产纯逻辑已下沉到独立 TaskMgrLite.Core.dll（含 TaskMgrLite.Interop 命名空间），
        // 不能扫测试程序集——测试程序集本身允许引用 ViewModel。
        foreach (Type type in typeof(ProcessCollector).Assembly.GetTypes())
            CollectUiReferences(type, offenders);

        True(offenders.Length == 0, offenders.ToString());
    }

    private static void CollectUiReferences(Type type, StringBuilder offenders)
    {
        const BindingFlags Declared =
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.DeclaredOnly;

        Report(type, type.BaseType, "基类型", offenders);

        foreach (Type contract in type.GetInterfaces())
            Report(type, contract, "接口", offenders);

        foreach (FieldInfo field in type.GetFields(Declared))
            Report(type, field.FieldType, "字段 " + field.Name, offenders);

        foreach (PropertyInfo property in type.GetProperties(Declared))
        {
            Report(type, property.PropertyType, "属性 " + property.Name, offenders);

            foreach (ParameterInfo parameter in property.GetIndexParameters())
                Report(type, parameter.ParameterType, $"属性 {property.Name} 索引参数 {parameter.Name}", offenders);
        }

        foreach (EventInfo evt in type.GetEvents(Declared))
            Report(type, evt.EventHandlerType, "事件 " + evt.Name, offenders);

        foreach (ConstructorInfo ctor in type.GetConstructors(Declared))
        {
            foreach (ParameterInfo parameter in ctor.GetParameters())
                Report(type, parameter.ParameterType, "构造函数参数 " + parameter.Name, offenders);
        }

        foreach (MethodInfo method in type.GetMethods(Declared))
        {
            Report(type, method.ReturnType, $"方法 {method.Name} 返回值", offenders);

            foreach (ParameterInfo parameter in method.GetParameters())
                Report(type, parameter.ParameterType, $"方法 {method.Name} 参数 {parameter.Name}", offenders);
        }
    }

    private static void Report(Type owner, Type? candidate, string member, StringBuilder offenders)
    {
        if (candidate is null)
            return;

        // 数组、byref、指针先拆一层，再看元素类型本身
        if (candidate.IsByRef || candidate.IsArray || candidate.IsPointer)
        {
            Report(owner, candidate.GetElementType(), member, offenders);
            return;
        }

        // 开放泛型里的类型参数（TKey 之类）不是具体类型；具体实参由外层构造类型负责递归
        if (candidate.IsGenericParameter)
            return;

        if (IsUiType(candidate))
            offenders.AppendLine($"{owner.FullName} :: {member} -> {candidate.FullName}");

        if (!candidate.IsGenericType)
            return;

        foreach (Type argument in candidate.GetGenericArguments())
            Report(owner, argument, member, offenders);
    }

    private static bool IsUiType(Type type)
    {
        string? ns = type.Namespace;
        if (ns is null)
            return false;

        if (ns == "System.Windows" || ns.StartsWith("System.Windows.", StringComparison.Ordinal))
            return true;

        if (ns == "System.Xaml" || ns.StartsWith("System.Xaml.", StringComparison.Ordinal))
            return true;

        if (ns == "TaskMgrLite.ViewModels" || ns.StartsWith("TaskMgrLite.ViewModels.", StringComparison.Ordinal))
            return true;

        if (ns == "TaskMgrLite.Views" || ns.StartsWith("TaskMgrLite.Views.", StringComparison.Ordinal))
            return true;

        // 窗口和应用类型在根命名空间，不在上面的前缀里，单独列出来
        return type.FullName is "TaskMgrLite.MainWindow" or "TaskMgrLite.App";
    }
}
