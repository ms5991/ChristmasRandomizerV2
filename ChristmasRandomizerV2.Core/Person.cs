using Newtonsoft.Json;
using System;

namespace ChristmasRandomizerV2.Core
{
    public class Person
    {
        public string Name { get; }

        public string EmailAddress { get; }

        public Person(string name, string emailAddress)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("A person's name must not be blank.", nameof(name));
            this.Name = name;
            this.EmailAddress = emailAddress;
        }

        public override bool Equals(object obj)
        {
            if (obj == null) return false;

            if (obj.GetType() != typeof(Person)) return false;

            Person other = (Person)obj;

            return this.Name.Equals(other.Name, StringComparison.OrdinalIgnoreCase);
        }

        public override int GetHashCode()
        {
            return StringComparer.OrdinalIgnoreCase.GetHashCode(this.Name);
        }

        public override string ToString()
        {
            return this.Name;
        }
    }
}
