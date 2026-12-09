declare interface IUpsSyncAdminWebPartStrings {
  PropertyPaneDescription: string;
  ConnectionGroupName: string;
  ConnectionInfo: string;
  ApiUrlLabel: string;
  AppIdUriLabel: string;
  TemplateUrlLabel: string;
  TemplateUrlDescription: string;
}

declare module 'UpsSyncAdminWebPartStrings' {
  const strings: IUpsSyncAdminWebPartStrings;
  export = strings;
}
