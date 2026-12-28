using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace AniMeido.Plugin.Bangumi;

public sealed partial class AccountPane
{
    private bool _showTransfer;
    private bool _taskSurface;
    private WorkflowStep? _step;
    private Control? _origin;
    private string _taskName="";

    private void AccountClick(object sender,RoutedEventArgs e)
    {
        if(_operation!=null)return;
        _showTransfer=_browsing=false;
        ShelfItems.ItemsSource=null;
        _message="";
        Render();
    }

    private void TransferHubClick(object sender,RoutedEventArgs e)
    {
        if(_operation!=null)return;
        _browsing=false;_showTransfer=true;
        ShelfItems.ItemsSource=null;
        _message="";
        Render();
    }

    private void StartTask(string name,Control? origin)
    {
        _taskSurface=true;_taskName=name;_origin=origin;
        StepTitle.Text=name;StepContent.Content=null;
        WaitForStep();
        Render();
    }

    private void WaitForStep()
    {
        StepContext.Text=_taskName;
        StepLoading.Visibility=Visibility.Visible;StepLoading.IsIndeterminate=true;
        StepScroll.IsEnabled=false;
        StepBack.Visibility=StepPrimary.Visibility=StepSecondary.Visibility=Visibility.Collapsed;
    }

    private void FinishTask()
    {
        _taskSurface=false;_step=null;StepContent.Content=null;StepLoading.IsIndeterminate=false;
        if(!_lifetime.IsCancellationRequested)
        {
            Render();
            if(_origin?.XamlRoot!=XamlRoot || _origin?.Focus(FocusState.Programmatic)!=true)
                (_browsing?(Control)CollectionFilter:TransferAction).Focus(FocusState.Programmatic);
        }
        _origin=null;
    }

    private void StepBackClick(object sender,RoutedEventArgs e)=>_step?.Hide();
    private void StepPrimaryClick(object sender,RoutedEventArgs e)
    {
        if(StepPrimary.IsEnabled)_step?.Complete(ContentDialogResult.Primary);
    }
    private void StepSecondaryClick(object sender,RoutedEventArgs e)=>_step?.Complete(ContentDialogResult.Secondary);
    private void WorkspaceKeyDown(object sender,KeyRoutedEventArgs e)
    {
        if(!e.Handled && e.Key==Windows.System.VirtualKey.Escape && _step!=null)
        {e.Handled=true;_step.Hide();}
    }

    private static Button EntryButton(string title,Action open)
    {
        var label=Line(title);
        var row=new Grid{ColumnSpacing=12};
        row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var arrow=new FontIcon{Glyph="\uE76C",FontSize=12,Opacity=.7};
        Grid.SetColumn(arrow,1);row.Children.Add(label);row.Children.Add(arrow);
        var button=new Button{Content=row,HorizontalAlignment=HorizontalAlignment.Stretch,
            HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(12,9,12,9)};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,title);
        button.Click+=(_,_)=>open();
        return button;
    }

    private static Grid Comparison(TransferPreview preview,bool import)
    {
        var grid=new Grid{ColumnSpacing=12,RowSpacing=6,Margin=new Thickness(0,6,0,12)};
        foreach(var width in new[]{GridLength.Auto,new GridLength(1,GridUnitType.Star),new GridLength(1,GridUnitType.Star)})
            grid.ColumnDefinitions.Add(new(){Width=width});
        for(int i=0;i<3;i++)grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        void Cell(int r,int c,string text,bool heading=false)
        {
            var label=Line(text);
            if(heading)label.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            Grid.SetRow(label,r);Grid.SetColumn(label,c);grid.Children.Add(label);
        }
        int local=import?2:1,remote=import?1:2;
        Cell(0,local,"本地",true);Cell(0,remote,"Bangumi",true);
        Cell(1,0,"标记");Cell(2,0,"评分");
        Cell(1,local,TransferRules.LocalLabel(preview.Local.Status));Cell(2,local,ScoreLabel(preview.Local.Rating));
        Cell(1,remote,preview.Remote==null?"未收藏":AccountClient.CollectionFilters[preview.Remote.Type]);
        Cell(2,remote,ScoreLabel(preview.Remote?.Rate));
        return grid;
    }

    private WorkflowStep Step(string title,object body,string close="返回")=>new(this,title,body,close);

    // 用户一直留在同一个窗口；每一步只更换正文和底部动作，不启动嵌套模态循环。
    private sealed class WorkflowStep(AccountPane pane,string title,object body,string close)
    {
        private TaskCompletionSource<ContentDialogResult>? _answer;
        private bool _enabled=true;
        internal string PrimaryButtonText {get;set;}="";
        internal string SecondaryButtonText {get;set;}="";
        internal bool IsPrimaryButtonEnabled
        {
            get=>_enabled;
            set{_enabled=value;if(pane._step==this)pane.StepPrimary.IsEnabled=value;}
        }

        internal Task<ContentDialogResult> ShowAsync()
        {
            pane._lifetime.Token.ThrowIfCancellationRequested();
            if(pane._step!=null)throw new InvalidOperationException("上一步尚未结束。");
            _answer=new(TaskCreationOptions.RunContinuationsAsynchronously);
            pane._step=this;
            pane.StepLoading.IsIndeterminate=false;pane.StepLoading.Visibility=Visibility.Collapsed;
            pane.StepScroll.IsEnabled=true;pane.StepTitle.Text=title;
            pane.StepContent.Content=body is string message?Line(message):body;
            pane.StepScroll.ChangeView(null,0,null,true);
            pane.StepBack.Content=close;pane.StepBack.Visibility=Visibility.Visible;
            void Set(Button b,string label)
            {
                b.Content=new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center};
                b.Visibility=Show(label.Length!=0);
            }
            Set(pane.StepPrimary,PrimaryButtonText);Set(pane.StepSecondary,SecondaryButtonText);
            pane.StepPrimary.IsEnabled=_enabled;
            pane.Render();
            var first=FocusManager.FindFirstFocusableElement(pane.StepContent) as Control;
            if(first?.Focus(FocusState.Programmatic)!=true)pane.StepBack.Focus(FocusState.Programmatic);
            return _answer.Task;
        }

        internal void Hide()=>Complete(ContentDialogResult.None);
        internal void Complete(ContentDialogResult result)
        {
            if(pane._step!=this)return;
            pane._step=null;pane.WaitForStep();
            _answer!.TrySetResult(result);
        }
    }
}
