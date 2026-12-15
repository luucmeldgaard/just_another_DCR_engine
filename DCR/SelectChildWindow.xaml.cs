using DCR.Core;
using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace DCR
{
    /// <summary>
    /// Interaction logic for SelectChildWindow.xaml
    /// </summary>
    public partial class SelectChildWindow : Window
    {
        public TreeNode? SelectedNode { get; private set; }

        public SelectChildWindow(IReadOnlyList<TreeNode> children)
        {
            InitializeComponent();
            ChildList.ItemsSource = children
                .Select(child => new ChildOption(child.graph.name, child))
                .ToList();
        }

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            if (ChildList.SelectedItem is ChildOption option)
            {
                SelectedNode = option.Node;
                DialogResult = true;
            }
        }

        public record ChildOption(string Name, TreeNode Node);
    }
}
