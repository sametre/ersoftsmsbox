using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    private readonly PanelControl applicationSettingsPanel=new(){Name="applicationSettingsPanel",Dock=DockStyle.Fill,Visible=false,AutoScroll=true,BorderStyle=BorderStyles.NoBorder};
    private readonly CheckEdit settingsPaymentThanks=new(){Name="settingsPaymentThanks",Text="Yeni ödeme tamamlandığında otomatik teşekkür SMS'i gönder"};
    private readonly CheckEdit settingsDailyDue=new(){Name="settingsDailyDue",Text="Geciken taksitler için her gün otomatik hatırlatma gönder"};
    private readonly CheckEdit settingsIncludeLegal=new(){Name="settingsIncludeLegal",Text="Avukat takibindeki müşterileri dahil et"};
    private readonly CheckEdit settingsIncludeExecution=new(){Name="settingsIncludeExecution",Text="İcra takibindeki müşterileri dahil et"};
    private readonly CheckEdit settingsPeriodic=new(){Name="settingsPeriodic",Text="Toplu SMS ekranındaki kayıtlı zamanlı planları çalıştır"};
    private readonly CheckEdit settingsStartup=new(){Name="settingsStartup",Text="Windows açıldığında programı başlat"};
    private readonly ComboBoxEdit settingsThanksTemplate=new(){Name="settingsThanksTemplate"};
    private readonly MemoEdit settingsThanksPreview=new(){Name="settingsThanksPreview",Height=60};
    private readonly TimeEdit settingsDueFrom=new(){Name="settingsDueFrom",Width=110};
    private readonly TimeEdit settingsDueTo=new(){Name="settingsDueTo",Width=110};
    private readonly SimpleButton settingsSave=new(){Name="settingsSave",Text="Kaydet",MinimumSize=new Size(140,36)};
    private readonly LabelControl settingsStatus=new(){Name="settingsStatus",AutoSizeMode=LabelAutoSizeMode.Vertical,Anchor=AnchorStyles.Left|AnchorStyles.Right};
    private bool settingsLoading,settingsSaving,settingsChangesPending;
    private readonly HashSet<string> settingsEditedFields=[];
    private sealed record SettingsTemplateOption(string Key,string Name,string Text){public override string ToString()=>Name;}

    private Control CreateApplicationSettingsPanel()
    {
        TableLayoutPanel root=new(){Dock=DockStyle.Top,AutoSize=true,ColumnCount=1,Padding=new Padding(5)};
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        void Add(Control c){c.Anchor=AnchorStyles.Left|AnchorStyles.Right;c.Margin=new Padding(8,3,8,3);root.Controls.Add(c);}
        void Heading(string title){LabelControl label=new(){Text=title,AutoSizeMode=LabelAutoSizeMode.Vertical};label.Appearance.FontStyleDelta=FontStyle.Bold;Add(label);}
        Heading("Ödeme sonrası teşekkür");
        Add(settingsPaymentThanks);
        Add(new LabelControl{Text="Yeni ödeme fişi için bir teşekkür gönderilir. Aşağıdaki gönderim saatleri içinde, merkez hariç, bakiyesi pozitif ve geciken taksiti olan müşteriler kapsamdadır. Bakiyesini kapatan müşteriye otomatik teşekkür gönderilmez.",AutoSizeMode=LabelAutoSizeMode.Vertical});
        settingsThanksTemplate.Properties.TextEditStyle=TextEditStyles.DisableTextEditor;
        settingsThanksTemplate.SelectedIndexChanged+=(_,_)=>settingsThanksPreview.Text=(settingsThanksTemplate.SelectedItem as SettingsTemplateOption)?.Text ?? "";
        Add(settingsThanksTemplate);settingsThanksPreview.Properties.ReadOnly=true;Add(settingsThanksPreview);
        SimpleButton edit=new(){Name="settingsEditThanksTemplate",Text="Şablonlarda düzenle",AutoSize=true};
        edit.Click+=(_,_)=>ShowModule("Templates");Add(edit);
        Heading("Günlük taksit hatırlatmaları");
        Add(settingsDailyDue);Add(settingsIncludeLegal);Add(settingsIncludeExecution);
        Add(new LabelControl{Text="Vadesi geçmiş kalan taksit tutarı kullanılır. Aynı cari ve telefon için aynı gün ikinci günlük hatırlatma gönderilmez.",AutoSizeMode=LabelAutoSizeMode.Vertical});
        foreach(TimeEdit editor in new[]{settingsDueFrom,settingsDueTo})
        {
            editor.Properties.DisplayFormat.FormatType=editor.Properties.EditFormat.FormatType=DevExpress.Utils.FormatType.DateTime;
            editor.Properties.DisplayFormat.FormatString=editor.Properties.EditFormat.FormatString="HH:mm";
            editor.Properties.EditMask="HH:mm";editor.Properties.UseMaskAsDisplayFormat=true;
        }
        Add(CreateToolbar(new LabelControl{Text="Otomatik SMS gönderim saatleri (Türkiye):"},settingsDueFrom,new LabelControl{Text="–"},settingsDueTo));
        Add(new LabelControl{Text="Taksit, doğum günü, kampanya ve ödeme teşekkürü SMS'leri yalnızca bu saatler arasında gönderilir. Saatleri değiştirip Kaydet'e basın.",AutoSizeMode=LabelAutoSizeMode.Vertical});
        Heading("Çalışma tercihleri");Add(settingsPeriodic);Add(settingsStartup);
        SimpleButton automation = new() { Name="settingsOpenAutomation",Text="Otomatik Mesajlar penceresini aç",AutoSize=true };
        automation.Click+=(_,_)=>ShowAutomaticMessages();Add(automation);
        settingsSave.ImageOptions.SvgImage=menuImages["Ready"];
        settingsSave.Click+=async(_,_)=>await SaveApplicationSettingsAsync();
        Add(settingsSave);Add(settingsStatus);applicationSettingsPanel.Controls.Add(root);
        foreach(BaseEdit editControl in new BaseEdit[]{settingsPaymentThanks,settingsDailyDue,settingsIncludeLegal,settingsIncludeExecution,settingsPeriodic,settingsStartup,settingsThanksTemplate,settingsDueFrom,settingsDueTo})
            editControl.EditValueChanged+=(_,_)=>{if(!settingsLoading){settingsChangesPending=true;settingsEditedFields.Add(editControl.Name);}};
        return applicationSettingsPanel;
    }
    private async void ShowApplicationSettings()
    {
        SelectRibbonPage("SettingsPage");ActivateWorkspace(applicationSettingsPanel);
        sectionTitle.Text="Uygulama Ayarları";sectionDescription.Text="Otomatik teşekkür, günlük hatırlatmalar ve çalışma tercihleri.";
        applicationSettingsPanel.Visible=true;
        if(settingsLoading||settingsChangesPending)return;settingsLoading=true;settingsSave.Enabled=false;
        try
        {
            ReminderSettings saved=await reminderStore.LoadAsync();
            var category=await templateStore.LoadAsync();var own=await customTemplateStore.LoadAsync();
            if(IsDisposed)return;
            settingsPaymentThanks.Checked=saved.PaymentThanksEnabled;settingsDailyDue.Checked=saved.Enabled&&saved.DueRemindersEnabled;
            settingsIncludeLegal.Checked=saved.IncludeLegal;settingsIncludeExecution.Checked=saved.IncludeExecution;
            settingsPeriodic.Checked=saved.Enabled&&saved.PeriodicPlansEnabled;settingsStartup.Checked=saved.StartWithWindows;
            (TimeOnly windowStart,TimeOnly windowEnd)=saved.OfficeAutomationPolicy ? OfficeAutomationPolicy.Window(saved) : (saved.StartTime,saved.EndTime);
            settingsDueFrom.Time=DateTime.Today.Add(windowStart.ToTimeSpan());settingsDueTo.Time=DateTime.Today.Add(windowEnd.ToTimeSpan());
            settingsDueFrom.Enabled=settingsDueTo.Enabled=true;
            List<SettingsTemplateOption> options=[];
            if(saved.PaymentThanksTemplateKey.Length==0&&saved.PaymentThanksTemplate!=PaymentThanksPlanner.DefaultTemplate)
                options.Add(new("","Kayıtlı teşekkür metni",saved.PaymentThanksTemplate));
            if(category.TryGetValue("PaymentThanks",out string? thanks)&&!string.IsNullOrWhiteSpace(thanks))
                options.Add(new(PlanTemplates.CategoryPrefix+"PaymentThanks","Sabit: Ödeme sonrası teşekkür",thanks));
            options.AddRange(own.Where(t=>!string.IsNullOrWhiteSpace(t.Text)).Select(t=>new SettingsTemplateOption(PlanTemplates.CustomKey(t.Name),"Özel: "+t.Name,t.Text)));
            settingsThanksTemplate.Properties.Items.Clear();settingsThanksTemplate.Properties.Items.AddRange(options.ToArray());
            int index=options.FindIndex(o=>o.Key==saved.PaymentThanksTemplateKey);settingsThanksTemplate.SelectedIndex=options.Count==0 ? -1 : Math.Max(index,0);
            settingsStatus.Text=reminderStatus.Length>0 ? reminderStatus : "Kaydet ile seçimleriniz uygulanır. Bağlantı Ofis Yönetimi > Veritabanı Ayarları ekranından yapılır.";
            settingsEditedFields.Clear();
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {if(!IsDisposed)settingsStatus.Text="Ayarlar okunamadı. Kayıt dosyalarını kontrol edin.";}
        finally{settingsLoading=false;if(!IsDisposed)settingsSave.Enabled=true;}
    }
    private async Task SaveApplicationSettingsAsync()
    {
        if(settingsSaving||settingsLoading)return;settingsSaving=true;settingsSave.Enabled=false;applicationSettingsPanel.Enabled=false;
        try
        {
            var edited=new HashSet<string>(settingsEditedFields);
            bool Changed(string name)=>edited.Contains(name);
            bool featureChanged=Changed("settingsDailyDue")||Changed("settingsPeriodic");
            bool hoursChanged=Changed("settingsDueFrom")||Changed("settingsDueTo");
            bool thanks=settingsPaymentThanks.Checked,due=settingsDailyDue.Checked,periodic=settingsPeriodic.Checked,
                legal=settingsIncludeLegal.Checked,execution=settingsIncludeExecution.Checked,startup=settingsStartup.Checked;
            bool templateChanged=Changed("settingsThanksTemplate")||Changed("settingsPaymentThanks")&&thanks;
            if(templateChanged&&thanks&&settingsThanksTemplate.SelectedItem is not SettingsTemplateOption)throw new ArgumentException("Ödeme teşekkür şablonunu seçin.");
            var selected=settingsThanksTemplate.SelectedItem as SettingsTemplateOption;
            TimeOnly from=TimeOnly.FromDateTime(settingsDueFrom.Time),to=TimeOnly.FromDateTime(settingsDueTo.Time);
            from=new(from.Hour,from.Minute);to=new(to.Hour,to.Minute);
            if(from>=to)throw new ArgumentException("Gönderim başlangıç saati bitiş saatinden önce olmalıdır.");
            ReminderSettings changed=await reminderStore.UpdateAsync(current=>current with{
                Enabled=featureChanged?periodic||due:current.Enabled,PeriodicPlansEnabled=featureChanged?periodic:current.PeriodicPlansEnabled,DueRemindersEnabled=featureChanged?due:current.DueRemindersEnabled,
                IncludeLegal=Changed("settingsIncludeLegal")?legal:current.IncludeLegal,IncludeExecution=Changed("settingsIncludeExecution")?execution:current.IncludeExecution,
                PaymentThanksEnabled=Changed("settingsPaymentThanks")?thanks:current.PaymentThanksEnabled,
                PaymentThanksTemplate=templateChanged?selected?.Text??current.PaymentThanksTemplate:current.PaymentThanksTemplate,
                PaymentThanksTemplateKey=templateChanged?selected?.Key??current.PaymentThanksTemplateKey:current.PaymentThanksTemplateKey,
                PaymentThanksSince=Changed("settingsPaymentThanks")&&thanks&&!current.PaymentThanksEnabled ? null : current.PaymentThanksSince,
                StartWithWindows=Changed("settingsStartup")?startup:current.StartWithWindows,
                StartTime=hoursChanged?from:current.StartTime,EndTime=hoursChanged?to:current.EndTime,CustomSendWindow=hoursChanged||current.CustomSendWindow
            });
            settingsChangesPending=false;
            settingsEditedFields.Clear();
            StartAutomaticReminders();if(ConnectDatabaseOnStartup)await ConfigureContinuousRunAsync();
            if(!IsDisposed)settingsStatus.Text=$"Ayarlar kaydedildi. Gönderim saatleri: {from:HH:mm}–{to:HH:mm} · Ödeme teşekkürü: "+(changed.PaymentThanksEnabled?"açık":"kapalı")+" · Günlük hatırlatma: "+(changed.Enabled&&changed.DueRemindersEnabled?"açık":"kapalı");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        {if(!IsDisposed)settingsStatus.Text=e is ArgumentException ? e.Message : "Ayarlar kaydedilemedi.";}
        finally{settingsSaving=false;if(!IsDisposed){settingsSave.Enabled=true;applicationSettingsPanel.Enabled=true;}}
    }
}
