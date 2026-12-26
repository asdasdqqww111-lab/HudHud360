using HudHud360.Domain.Logic;
using K = HudHud360.Domain.Logic.OperationKind;
using T = HudHud360.Domain.Logic.OperationType;

namespace HudHud360.Engines.Operations;

/// <summary>Fresh, unbound drafts. No table or account is selected on the user's behalf.</summary>
public static class OperationTemplates
{
    private static OperationVariable Input(string name,T type=T.Decimal,string fallback="") => new(){Name=name,Type=type,Default=fallback};
    private static OperationNode Step(K kind,string name,string expr="",string target="") => new(){Kind=kind,Name=name,Expression=expr,Target=target};
    private static OperationNode Return(string expr) => Step(K.Return,"إرجاع النتيجة",expr,"Result");
    private static ComplexOperation Chain(string name,string category,OperationVariable[] inputs, params OperationNode[] steps)
    {
        var op = new ComplexOperation { Name=name, Category=category, Variables=[..inputs], Nodes=[Step(K.Start,"البداية"),..steps] };
        for (int i=1;i<op.Nodes.Count;i++)
        {
            var prev=op.Nodes[i-1];
            if (prev.Kind is not (K.End or K.Return or K.Stop)) prev.Next=op.Nodes[i].Id;
            op.Nodes[i].Y=40+i*118;
        }
        op.Description="المدخلات: "+string.Join("، ", inputs.Select(v=>v.Name))+". المخرج: Result. النسب بالنقاط المئوية.";
        return op;
    }
    public static List<ComplexOperation> Create()
    {
        var discount=Step(K.Set,"احتساب الخصم","DISCOUNT([Amount],[DiscountRate])","DiscountAmount");
        var first=Step(K.Update,"حدد الجدول والحقل الأول","[FirstId]");
        var second=Step(K.Update,"حدد الجدول والحقل الثاني","[SecondId]");
        first.Bindings["FirstField"]="[FirstValue]";
        second.Bindings["SecondField"]="[SecondValue]";
        var multi=Chain("تحديث جدولين في معاملة واحدة","البيانات",
            [Input("RequestId",T.String),Input("FirstId",T.Integer),Input("FirstValue",T.Object),Input("SecondId",T.Integer),Input("SecondValue",T.Object)],
            Step(K.Begin,"بدء المعاملة"),first,second,Step(K.Commit,"اعتماد التحديثين"),Return("true"));
        multi.IdempotencyKey="[RequestId]";
        multi.Description="اختر الجدولين واستبدل FirstField وSecondField بالحقول المقصودة. استخدم RequestId فريداً لكل طلب. اختبر أولاً دون حفظ البيانات.";
        var filter=Step(K.Filter,"تصفية القيم","[Item] >= [Minimum]","Selected");filter.Reference="Items";
        var map=Step(K.Map,"تحويل القيم","[Item] * [Factor]","Scaled");map.Reference="Selected";
        var parallel=Step(K.Parallel,"تقييم الربح والعمولة معاً");
        parallel.Bindings=new(){["ProfitValue"]="[Revenue]-[Cost]",["Fee"]="COMMISSION([Revenue],[Rate])"};
        var ratio=Step(K.Set,"قسمة مع مسار بديل","[Numerator]/[Denominator]","Ratio");
        var recovery=Return("[Fallback]");ratio.OnError=recovery.Id;
        var error=Chain("معالجة خطأ القسمة","تحكم",[Input("Numerator"),Input("Denominator"),Input("Fallback")],ratio,Return("[Ratio]"),recovery);
        recovery.X=300;recovery.Y=276;
        var periodic=Chain("جدولة الحسابات الدورية","تشغيل",[Input("FirstDate",T.Date),Input("IntervalDays",T.Integer)],
            Step(K.Validate,"تحقق من تكرار موجب","[IntervalDays] > 0"),Return("ADDDAYS([FirstDate],[IntervalDays])"));
        periodic.Description="احسب الموعد التالي، ثم انشر العملية واربطها بخطوة تشغيل عملية في سير عمل من نوع جدولة. لا يُنشئ القالب مهمة تلقائية.";
        return [
            Chain("إجمالي الفاتورة","مالي",[Input("Quantity"),Input("UnitPrice"),Input("DiscountRate",T.Decimal,"0"),Input("TaxRate",T.Decimal,"0")],Step(K.Set,"قيمة البنود","[Quantity]*[UnitPrice]","Gross"),Return("ROUND(INVOICE([Gross],[DiscountRate],[TaxRate]),2)")),
            Chain("صافي الراتب","مالي",[Input("Salary"),Input("Allowance"),Input("Deduction")],Return("ROUND(SALARY([Salary],[Allowance],[Deduction]),2)")),
            Chain("الضرائب والخصومات","مالي",[Input("Amount"),Input("DiscountRate"),Input("TaxRate")],discount,Return("ROUND(NET([Amount],[DiscountAmount],TAX([Amount]-[DiscountAmount],[TaxRate])),2)")),
            Chain("رصيد المخزون","مخزون",[Input("Opening"),Input("Incoming"),Input("Outgoing")],Return("BALANCE([Opening],[Incoming],[Outgoing])")),
            Chain("الكميات المتبقية","مخزون",[Input("Ordered"),Input("Delivered")],Return("[Ordered]-[Delivered]")),
            Chain("متوسط المبيعات","تحليل",[Input("Sales",T.List)],Return("AVG([Sales])")),
            Chain("التحقق من البيانات","تحقق",[Input("Email",T.String)],Return("ISEMAIL([Email])")),
            Chain("شروط الإدخال","تحقق",[Input("Value"),Input("Minimum"),Input("Maximum")],Step(K.Validate,"القيمة ضمن الحدود","BETWEEN([Value],[Minimum],[Maximum])"),Return("true")),
            Chain("مقارنة السجلات","تحليل",[Input("First",T.Dictionary),Input("Second",T.Dictionary)],Return("[First.Amount] = [Second.Amount]")),multi,
            Chain("معالجة مجموعة بيانات","البيانات",[Input("Items",T.List),Input("Minimum"),Input("Factor")],filter,map,Return("[Scaled]")),
            Chain("نسبة تحقيق الهدف","تحليل",[Input("Actual"),Input("Goal")],Step(K.Validate,"الهدف غير صفري","[Goal] != 0"),Return("ROUND(PERFORMANCE([Actual],[Goal]),2)")),
            Chain("عمليات متوازية","تحكم",[Input("Revenue"),Input("Cost"),Input("Rate")],parallel,Return("[ProfitValue]-[Fee]")),error,periodic,
            Chain("الفترات الزمنية","تاريخ",[Input("StartDate",T.Date),Input("EndDate",T.Date)],Return("DATEDIFF([StartDate],[EndDate])")),
            Chain("قواعد التسعير","مالي",[Input("Quantity"),Input("Threshold"),Input("WholesalePrice"),Input("RetailPrice")],Return("[Quantity]*IF([Quantity]>=[Threshold],[WholesalePrice],[RetailPrice])")),
            Chain("المستحقات","مالي",[Input("Amount"),Input("Paid")],Return("DUES([Amount],[Paid])"))
        ];
    }
}
