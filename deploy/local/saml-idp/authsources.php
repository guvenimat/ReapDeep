<?php

$config = array(
    'admin' => array(
        'core:AdminPassword',
    ),

    'example-userpass' => array(
        'exampleauth:UserPass',
        'saml.dave@saml.example.com:saml-dave-test' => array(
            'email' => 'saml.dave@saml.example.com',
            'displayName' => 'Dave Saml',
        ),
        'saml.erin@other.example.org:saml-erin-test' => array(
            'email' => 'saml.erin@other.example.org',
            'displayName' => 'Erin Other',
        ),
    ),

);
