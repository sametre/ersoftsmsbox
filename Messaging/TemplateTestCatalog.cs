namespace ERSoftSMSBox.Messaging;

internal sealed class TemplateTestItem(string key,string name,string preview,string error="")
{
    public string Key { get; }=key;
    public string Name { get; }=name;
    public bool Selected { get; set; }
    public string Preview { get; }=preview;
    public string Status { get; set; }=error.Length==0 ? "Hazır" : "Şablon hatası";
    public string Detail { get; set; }=error;
    public bool Valid { get; }=error.Length==0;
}

internal static class TemplateTestCatalog
{
    internal const string DefaultPhone="05446567243";
    internal static IReadOnlyList<TemplateTestItem> Build(IReadOnlyDictionary<string,string> categories,IReadOnlyList<CustomTemplate> custom,DateTime now)
    {
        List<TemplateTestItem> result=[];
        void Add(string key,string name,string text,MessageCategory? category=null)
        {
            if(string.IsNullOrWhiteSpace(text))return;
            try
            {
                int days=category?.MinDays??15;
                SmsRecipient sample=new("TEST-CARI","Örnek Müşteri","TEST","Örnek Mağaza",DefaultPhone,1250,now.AddDays(-days),days,
                    BirthDate:now.Date.AddYears(-30),DueDate:now.Date.AddDays(-days),OverdueAmount:650,OverdueCurrency:"TRY",OverdueInstallmentCount:2,
                    UseOverdueAmount:category?.Kind==MessageCategoryKind.DueRange,BalanceVerified:true);
                string rendered=SmsDraftService.PaymentPlaceholders.Any(text.Contains)
                    ? SmsDraftService.RenderPayment(sample,text,350,"TRY",now,"TEST-ODEME") : SmsDraftService.Render(sample,text);
                string preview=$"[TEST - ÖRNEK VERİ] {name}"+Environment.NewLine+rendered;
                if(preview.Length>960)throw new ArgumentException("Test başlığıyla mesaj sınırı aşılıyor; şablonu kısaltın.");
                result.Add(new(key,name,preview));
            }
            catch(ArgumentException e){result.Add(new(key,name,"",e.Message));}
        }
        foreach(var category in MessageCategory.WithTemplates)
            Add(PlanTemplates.CategoryKey(category),category.Name,categories.GetValueOrDefault(category.Key)??MessageTemplateStore.DefaultFor(category),category);
        foreach(var preset in SmsPresets.All)
        {
            string key=MessageTemplateStore.PresetKey(preset.Name);
            if(!categories.ContainsKey(key))Add(key,"Hazır: "+preset.Name,preset.Text);
        }
        foreach(var item in custom)Add(PlanTemplates.CustomKey(item.Name),"Özel: "+item.Name,item.Text);
        return result;
    }

    internal static IReadOnlyList<SmsOutgoing> Messages(IEnumerable<TemplateTestItem> items,string target,string runId)
    {
        string phone=SmsDraftService.NormalizePhone(target)??throw new ArgumentException("Geçerli bir test telefonu girin.");
        return items.Where(row=>row.Selected&&row.Valid).Select(row=>new SmsOutgoing("","Örnek Müşteri","","Örnek Mağaza",phone,
            row.Preview+Environment.NewLine+"Test kodu: "+runId,Source:"Test",PlanName:"Şablon testi: "+row.Name)).ToArray();
    }
}
