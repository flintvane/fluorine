using System;
using System.Threading;
using System.Windows.Forms;
using Fluorine;

namespace PersonDemo
{
    // Opens the same Person in two frontends, and a third WPF window that
    // demonstrates ObservableCollectionConverter on two dictionaries.
    //
    // A thread has one scheduler. WPF and WinForms therefore cannot share a
    // thread here: PropertyChanged from AutoNotify is raised on the scheduler
    // where the Person was constructed, and a WPF binding must hear that on
    // the dispatcher thread. The Person is created on a DispatcherScheduler.
    // The WinForms control is created on this thread, after
    // WinFormsScheduler.AttachToCurrent, and its FormsReactor reads the same
    // registers. A write in either window queues the other window's reaction
    // on that window's own scheduler.
    //
    // Closing this WinForms window returns from Application.Run and then shuts
    // the WPF scheduler down. Closing only the WPF window leaves this window
    // running; the Person stays alive with it.
    static class Program
    {
        [STAThread]
        static void Main()
        {
            var wpf = DispatcherScheduler.CreateNew("person-wpf", ApartmentState.STA);
            var person=wpf.Run(() =>
            {
                var person = new Person();
                new PersonWindow(person).Show();
                new DictionaryViewsWindow().Show();
                return person;
            });

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new PersonForm(person));

            wpf.Shutdown();
        }
    }
}
